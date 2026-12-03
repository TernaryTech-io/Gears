using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;
using Ternary.Gears.Querying;

namespace Ternary.Gears.Core.Tests;

/// <summary>The relationships queries join along (Query-Joins-Plan, step 2), and how a query's relationship joins are worked out.</summary>
public class QueryRelationsTests
{
    private static RecordModel Model(string name, params RelationModel[] relations) => new()
    {
        Name = name,
        Properties = [new PropertyModel { Name = "Name", Type = PropertyType.String }],
        Relations = [.. relations]
    };

    /// <summary>
    /// A shop: an order has one customer, whose orders it lists back; an order lists its lines
    /// (single-sided, so each line keeps OrderId); students and courses list each other; a ticket
    /// has a priority (a dataset) and tags (a multi-select dataset).
    /// </summary>
    private static ModelDocument Shop() => new()
    {
        Models =
        [
            Model("Customer", new RelationModel { Name = "Orders", Kind = RelationKind.HasMany, Target = "Order", InverseProperty = "Customer" }),
            Model("Order",
                new RelationModel { Name = "Customer", Kind = RelationKind.HasOne, Target = "Customer", InverseProperty = "Orders" },
                new RelationModel { Name = "Lines", Kind = RelationKind.HasMany, Target = "Line" }),
            Model("Line"),
            Model("Student", new RelationModel { Name = "Courses", Kind = RelationKind.HasMany, Target = "Course", InverseProperty = "Students" }),
            Model("Course", new RelationModel { Name = "Students", Kind = RelationKind.HasMany, Target = "Student", InverseProperty = "Courses" }),
            Model("Ticket",
                new RelationModel { Name = "Priority", Kind = RelationKind.HasOne, Target = "Priority", InverseRelation = InverseKind.SingleSided },
                new RelationModel { Name = "Tags", Kind = RelationKind.HasMany, Target = "Tag", InverseRelation = InverseKind.ToMany })
        ],
        Datasets = [new DatasetModel { Name = "Priority" }, new DatasetModel { Name = "Tag", Multiple = true }]
    };

    [Fact]
    public void A_has_one_and_its_other_side_match_the_key_the_order_holds()
    {
        var document = Shop();

        var customer = Assert.Single(QueryRelations.Of(document, "Order", Tables), r => r.Name == "Customer");
        Assert.Equal(("Customer", false, (QueryLink?)null), (customer.Target, customer.Many, customer.Link));
        Assert.Equal([new JoinMatch("CustomerId", "Id")], customer.On);

        // Customer lists its orders, so the other side is that relation, not Order.Customer again.
        var orders = Assert.Single(QueryRelations.Of(document, "Customer", Tables));
        Assert.Equal(("Orders", "Order", true), (orders.Name, orders.Target, orders.Many));
        Assert.Equal([new JoinMatch("Id", "CustomerId")], orders.On);
    }

    [Fact]
    public void A_single_sided_has_many_matches_the_key_its_targets_keep_and_is_offered_back()
    {
        var document = Shop();

        var lines = Assert.Single(QueryRelations.Of(document, "Order", Tables), r => r.Name == "Lines");
        Assert.True(lines.Many);
        Assert.Equal([new JoinMatch("Id", "OrderId")], lines.On);

        // From a line: its order, one, through the key it keeps.
        var order = Assert.Single(QueryRelations.Of(document, "Line", Tables));
        Assert.Equal(("Order.Lines", "Order", false), (order.Name, order.Target, order.Many));
        Assert.Equal([new JoinMatch("OrderId", "Id")], order.On);
    }

    /// <summary>
    /// The join tables as an EF model snapshot has them: a record's entity first (skipped), then
    /// the join entities' columns and table, and later their foreign keys. EF named the ticket's
    /// column Ticket1Id (a dataset's own Order property does that to OrderId), and the course's
    /// column has a name of its own.
    /// </summary>
    private const string Snapshot = """
        modelBuilder.Entity("Shop.Models.Course", b =>
            {
                b.Property<string>("Id")
                    .HasColumnType("text");

                b.ToTable("Course", "public");
            });

        modelBuilder.Entity("CourseStudent", b =>
            {
                b.Property<string>("CoursesId")
                    .HasColumnType("text")
                    .HasColumnName("courses_id");

                b.Property<string>("StudentsId")
                    .HasColumnType("text");

                b.HasKey("CoursesId", "StudentsId");

                b.ToTable("CourseStudent", "public");
            });

        modelBuilder.Entity("TagTicket", b =>
            {
                b.Property<byte[]>("TagsId")
                    .HasColumnType("varbinary(12)");

                b.Property<byte[]>("Ticket1Id")
                    .HasColumnType("varbinary(12)");

                b.HasKey("TagsId", "Ticket1Id");

                b.ToTable("TagTicket");
            });

        modelBuilder.Entity("CourseStudent", b =>
            {
                b.HasOne("Shop.Models.Course", null)
                    .WithMany()
                    .HasForeignKey("CoursesId")
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();

                b.HasOne("Shop.Models.Student", null)
                    .WithMany()
                    .HasForeignKey("StudentsId")
                    .IsRequired();
            });

        modelBuilder.Entity("TagTicket", b =>
            {
                b.HasOne("Shop.Models.Tag", null)
                    .WithMany()
                    .HasForeignKey("TagsId");

                b.HasOne("Shop.Models.Ticket", null)
                    .WithMany()
                    .HasForeignKey("Ticket1Id");
            });
        """;

    private static readonly IReadOnlyList<JoinTable> Tables = JoinTables.Parse(Snapshot);

    [Fact]
    public void The_join_tables_come_from_the_model_snapshot()
    {
        Assert.Equal(2, Tables.Count);
        var courses = Tables.Single(t => t.Table == "CourseStudent");
        Assert.Equal("public", courses.Schema);
        Assert.Equal([("Course", "courses_id"), ("Student", "StudentsId")], courses.Keys);
        var tags = Tables.Single(t => t.Table == "TagTicket");
        Assert.Null(tags.Schema);
        Assert.Equal([("Tag", "TagsId"), ("Ticket", "Ticket1Id")], tags.Keys);
        Assert.Empty(JoinTables.Parse(null));
    }

    [Fact]
    public void A_many_to_many_goes_through_the_join_table_ef_made()
    {
        var document = Shop();

        // Both sides list the other.
        var courses = Assert.Single(QueryRelations.Of(document, "Student", Tables));
        Assert.Empty(courses.On);
        Assert.Equal(new QueryLink("CourseStudent", "public", new JoinMatch("Id", "StudentsId"), new JoinMatch("courses_id", "Id")), courses.Link);
        var students = Assert.Single(QueryRelations.Of(document, "Course", Tables));
        Assert.Equal(new QueryLink("CourseStudent", "public", new JoinMatch("Id", "courses_id"), new JoinMatch("StudentsId", "Id")), students.Link);

        // A multi-select dataset: only the ticket lists its tags.
        var tags = Assert.Single(QueryRelations.Of(document, "Ticket", Tables), r => r.Name == "Tags");
        Assert.Equal(new QueryLink("TagTicket", null, new JoinMatch("Id", "Ticket1Id"), new JoinMatch("TagsId", "Id")), tags.Link);
        var tickets = Assert.Single(QueryRelations.Of(document, "Tag", Tables), r => r.Name == "Ticket.Tags");
        Assert.Equal(new QueryLink("TagTicket", null, new JoinMatch("Id", "TagsId"), new JoinMatch("Ticket1Id", "Id")), tickets.Link);

        // Without the table (saved, not built yet), it isn't offered.
        Assert.DoesNotContain(QueryRelations.Of(document, "Ticket", []), r => r.Name == "Tags");
        Assert.Empty(QueryRelations.Of(document, "Student", []));
    }

    [Fact]
    public void A_dataset_property_joins_its_dataset()
    {
        var priority = Assert.Single(QueryRelations.Of(Shop(), "Ticket", Tables), r => r.Name == "Priority");

        Assert.Equal(("Priority", false), (priority.Target, priority.Many));
        Assert.Equal([new JoinMatch("PriorityId", "Id")], priority.On);
        Assert.Contains(QuerySchema.Datasets(Shop(), DataSourceProvider.PgSql), s => s.Name == "Priority" && s.Field("DisplayValue") is not null);
    }

    [Fact]
    public void One_to_ones_and_lists_stored_with_the_record_are_not_joined()
    {
        var document = new ModelDocument
        {
            Models =
            [
                Model("Person",
                    new RelationModel { Name = "Passport", Kind = RelationKind.HasOne, Target = "Passport", InverseProperty = "Holder", InverseRelation = InverseKind.ToOne },
                    new RelationModel { Name = "Notes", Kind = RelationKind.HasMany, Target = "Note", StoreAsCollection = true }),
                Model("Passport", new RelationModel { Name = "Holder", Kind = RelationKind.HasOne, Target = "Person", InverseProperty = "Passport", InverseRelation = InverseKind.ToOne }),
                Model("Note")
            ]
        };

        Assert.Empty(QueryRelations.Of(document, "Person", Tables));
        Assert.Empty(QueryRelations.Of(document, "Note", Tables));
    }

    private static IReadOnlyList<QuerySource> Sources(ModelDocument document)
        => [.. QuerySchema.Build(document, DataSourceProvider.PgSql).Select(s => s.Source), .. QuerySchema.Datasets(document, DataSourceProvider.PgSql)];

    private static TranslatedQuery Translate(ModelDocument document, QueryModel query)
    {
        var (expanded, sources) = QueryRelations.Expand(query, Sources(document), m => QueryRelations.Of(document, m, Tables));
        return QueryTranslator.Translate(expanded, sources, QueryDialect.PostgreSql);
    }

    [Fact]
    public void A_relationship_join_is_worked_out_from_its_name()
    {
        var document = Shop();

        // Its source and fields are worked out again, whatever was saved with it.
        var result = Translate(document, new QueryModel
        {
            Source = "Line",
            Joins =
            [
                new QueryJoin { Name = "Order", Relation = "Order.Lines", Source = "Stale", On = [new JoinMatch("Gone", "Id")] },
                new QueryJoin { Name = "Customer", From = "Order", Relation = "Customer", Kind = JoinKind.Left }
            ],
            Columns = ["Name", "Order.Name", "Customer.Name"]
        });

        Assert.Contains(
            """
            FROM "Line" AS "Line"
            INNER JOIN "Order" AS "Order" ON "Line"."OrderId" = "Order"."Id"
            LEFT JOIN "Customer" AS "Customer" ON "Order"."CustomerId" = "Customer"."Id"
            """.ReplaceLineEndings("\n"), result.Text);
    }

    [Fact]
    public void A_many_to_many_joins_twice_and_leaves_its_join_table_out_of_the_columns()
    {
        var result = Translate(Shop(), new QueryModel
        {
            Source = "Ticket",
            Joins =
            [
                new QueryJoin { Name = "Tags", Relation = "Tags", Kind = JoinKind.Left },
                new QueryJoin { Name = "Priority", Relation = "Priority" }
            ]
        });

        Assert.Contains(
            """
            FROM "Ticket" AS "Ticket"
            LEFT JOIN "TagTicket" AS "Tags~" ON "Ticket"."Id" = "Tags~"."Ticket1Id"
            LEFT JOIN "Tag" AS "Tags" ON "Tags~"."TagsId" = "Tags"."Id"
            INNER JOIN "Priority" AS "Priority" ON "Ticket"."PriorityId" = "Priority"."Id"
            """.ReplaceLineEndings("\n"), result.Text);
        var columns = result.Columns.Select(c => c.Name).ToList();
        Assert.Equal(["Id", "Name", "PriorityId"], columns.Take(3));
        Assert.Contains("Tags.DisplayValue", columns);
        Assert.Contains("Priority.DisplayValue", columns);
        Assert.DoesNotContain(columns, c => c.Contains('~'));

        // Grouped, the join table is only matched through.
        var counted = Translate(Shop(), new QueryModel
        {
            Source = "Ticket",
            Joins = [new QueryJoin { Name = "Tags", Relation = "Tags" }],
            GroupBy = [new QueryGroup("Tags.DisplayValue")],
            Aggregates = [new QueryAggregate(AggregateFunction.Count)]
        });
        Assert.StartsWith("SELECT \"Tags\".\"DisplayValue\" AS \"Tags.DisplayValue\", COUNT(*) AS \"Count\"", counted.Text);
    }

    [Fact]
    public void A_join_whose_relationship_is_gone_keeps_its_fields_or_says_so()
    {
        var document = Shop();

        // Saved with its fields: they still match.
        var kept = Translate(document, new QueryModel
        {
            Source = "Order",
            Joins = [new QueryJoin { Name = "Client", Source = "Customer", Relation = "Client", On = [new JoinMatch("CustomerId", "Id")] }]
        });
        Assert.Contains("INNER JOIN \"Customer\" AS \"Client\" ON \"Order\".\"CustomerId\" = \"Client\".\"Id\"", kept.Text);

        var error = Assert.Throws<GearsException>(() => Translate(document, new QueryModel
        {
            Source = "Order",
            Joins = [new QueryJoin { Name = "Client", Relation = "Client" }]
        }));
        Assert.Equal("Client follows Client, which Order doesn't have any more. Choose what it joins again.", error.Message);
    }

    [Fact]
    public void A_database_data_sources_foreign_keys_join_within_it()
    {
        // crm.Account (AccountNo) and crm.Contact, whose AccountRef is its account's key.
        List<RecordModel> models =
        [
            new()
            {
                Name = "Account", StoredName = "accounts", Schema = "crm",
                Properties = [new PropertyModel { Name = "AccountNo", Type = PropertyType.Int, Key = 0 }, new PropertyModel { Name = "Title", Type = PropertyType.String }]
            },
            new()
            {
                Name = "Contact", StoredName = "contacts", Schema = "crm",
                Properties = [new PropertyModel { Name = "ContactNo", Type = PropertyType.Int, Key = 0 }, new PropertyModel { Name = "AccountRef", Type = PropertyType.Int }],
                Relations = [new RelationModel { Name = "Account", Kind = RelationKind.HasOne, Target = "Account", ForeignKey = "AccountRef" }]
            }
        ];

        var account = Assert.Single(QueryRelations.OfDatabase(models, "Contact"));
        Assert.Equal([new JoinMatch("AccountRef", "AccountNo")], account.On);
        var contacts = Assert.Single(QueryRelations.OfDatabase(models, "Account"));
        Assert.Equal(("Contact.Account", "Contact", true), (contacts.Name, contacts.Target, contacts.Many));
        Assert.Equal([new JoinMatch("AccountNo", "AccountRef")], contacts.On);

        var source = new DataSourceOptions("Crm", null, DataSourceKind.Database, null, null, null, Models: models,
            Database: new DatabaseConnection { Provider = DataSourceProvider.PgSql, Secret = "crm" });
        var text = DatabaseReads.Translate(source, new QueryModel
        {
            Source = "Account",
            Joins = [new QueryJoin { Name = "Contacts", Relation = "Contact.Account", Kind = JoinKind.Left }],
            Columns = ["Title", "Contacts.ContactNo"]
        }).Text;
        Assert.Contains("FROM \"crm\".\"accounts\" AS \"Account\"\nLEFT JOIN \"crm\".\"contacts\" AS \"Contacts\" ON \"Account\".\"AccountNo\" = \"Contacts\".\"AccountRef\"", text);
    }
}
