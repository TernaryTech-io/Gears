using System.Text.Json.Serialization;
using Ternary.Data.Query;

namespace Ternary.Gears.Views;

/// <summary>
/// A view or page of the app (D11c), stored as <c>.gears/views/{Name}.json</c>. Views show one
/// model: a table, a form or a detail view. Pages stack views and appear in the app's menu.
/// </summary>
/// <remarks>JSON carries the kind first: <c>{"kind": "table", …}</c>, <c>form</c>, <c>detail</c> or <c>page</c>.</remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(TableView), "table")]
[JsonDerivedType(typeof(FormView), "form")]
[JsonDerivedType(typeof(DetailView), "detail")]
[JsonDerivedType(typeof(PageView), "page")]
public abstract class ViewDefinition
{
    /// <summary>The name: unique in the project, and the file's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The heading shown above it; <see langword="null"/> for none (views) or the name (pages).</summary>
    public string? Title { get; set; }
}

/// <summary>A view of one model's records.</summary>
public abstract class ModelView : ViewDefinition
{
    /// <summary>The model's name.</summary>
    public string Model { get; set; } = string.Empty;
}

/// <summary>Records in rows: columns, a default sort and filter, pages, and the actions on them.</summary>
public sealed class TableView : ModelView
{
    /// <summary>The columns, in order.</summary>
    public List<ViewColumn> Columns { get; set; } = [];

    /// <summary>The default order, most significant first. Users can sort by a column instead.</summary>
    public List<QuerySort> Sort { get; set; } = [];

    /// <summary>The records it shows; <see langword="null"/> for all.</summary>
    public FilterGroup? Filter { get; set; }

    /// <summary>Rows per page.</summary>
    public int PageSize { get; set; } = 25;

    /// <summary>The form (of the same model) that creates and edits records; <see langword="null"/> for neither.</summary>
    public string? Form { get; set; }

    /// <summary>The detail view (of the same model) a row opens; <see langword="null"/> for none.</summary>
    public string? Detail { get; set; }

    /// <summary>Whether users with write access can add records (through <see cref="Form"/>).</summary>
    public bool AllowCreate { get; set; } = true;

    /// <summary>Whether users with write access can edit records (through <see cref="Form"/>).</summary>
    public bool AllowEdit { get; set; } = true;

    /// <summary>Whether users with write access can delete records.</summary>
    public bool AllowDelete { get; set; } = true;
}

/// <summary>A column of a <see cref="TableView"/>.</summary>
/// <param name="Field">A property, <c>Id</c>, or a has-one relation (shown as the related record).</param>
/// <param name="Label">The heading; <see langword="null"/> for the property's label or name.</param>
public sealed record ViewColumn(string Field, string? Label = null);

/// <summary>Fields to create or edit a record, in sections. Validation comes from the model.</summary>
public sealed class FormView : ModelView
{
    /// <summary>The sections, in order.</summary>
    public List<ViewSection> Sections { get; set; } = [];
}

/// <summary>One record, read-only, with lists of its related records.</summary>
public sealed class DetailView : ModelView
{
    /// <summary>The sections, in order. Every field is read-only.</summary>
    public List<ViewSection> Sections { get; set; } = [];

    /// <summary>Lists of related records, below the fields.</summary>
    public List<RelatedList> Related { get; set; } = [];

    /// <summary>The form (of the same model) its Edit action opens; <see langword="null"/> for none.</summary>
    public string? Form { get; set; }
}

/// <summary>A group of fields in one or two columns.</summary>
public sealed class ViewSection
{
    /// <summary>The section's heading; <see langword="null"/> for none.</summary>
    public string? Title { get; set; }

    /// <summary>1 or 2.</summary>
    public int Columns { get; set; } = 1;

    /// <summary>The fields, in order (across, then down).</summary>
    public List<ViewField> Fields { get; set; } = [];
}

/// <summary>A field of a form or detail view.</summary>
public sealed class ViewField
{
    /// <summary>A property, or a has-one relation (picked from the related records).</summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>The label; <see langword="null"/> for the property's label or name.</summary>
    public string? Label { get; set; }

    /// <summary>Shown but not editable (forms only).</summary>
    public bool ReadOnly { get; set; }
}

/// <summary>The records of a has-many relation, under a detail view.</summary>
public sealed class RelatedList
{
    /// <summary>The detail model's has-many relation.</summary>
    public string Relation { get; set; } = string.Empty;

    /// <summary>A table view of the relation's target model.</summary>
    public string View { get; set; } = string.Empty;
}

/// <summary>A page: views stacked top to bottom, listed in the app's menu.</summary>
public sealed class PageView : ViewDefinition
{
    /// <summary>The menu icon (a Lucide icon name, such as <c>i-lucide-shopping-cart</c>); <see langword="null"/> for the default.</summary>
    public string? Icon { get; set; }

    /// <summary>The position in the menu, lowest first; ties go by name.</summary>
    public int Order { get; set; }

    /// <summary>The views, top to bottom.</summary>
    public List<PageItem> Items { get; set; } = [];
}

/// <summary>A view on a page, optionally driven by another (master-detail).</summary>
public sealed class PageItem
{
    /// <summary>The view's name.</summary>
    public string View { get; set; } = string.Empty;

    /// <summary>
    /// The table above it on the page whose selected row drives it; <see langword="null"/> when it
    /// stands alone.
    /// </summary>
    public string? Master { get; set; }

    /// <summary>
    /// How it follows <see cref="Master"/>: <c>Id</c> shows the selected record itself (same
    /// model); otherwise a foreign key of this view's model (<c>OrderId</c>) that points to it.
    /// </summary>
    public string? Link { get; set; }
}
