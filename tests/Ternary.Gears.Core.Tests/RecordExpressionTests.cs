using Ternary.Gears.Expressions;
using Ternary.Gears.Pages;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Related-Records-Plan step 4, on the server's side alone: the page checker's rules for
/// <c>record('Model', key, 'Source'?)</c>, and a record read without a reader (null). The cases
/// both sides share are in ExpressionCases.json (the Pipelines tests' ExpressionTests).
/// </summary>
public class RecordExpressionTests
{
    private static readonly ExpressionScope Scope = new(new Dictionary<string, PageComponent>(), [], [], [new PageParam { Name = "id" }], []);

    [Fact]
    public void The_pages_checker_knows_record_and_wants_its_model_written_as_text()
    {
        Assert.Null(PageExpressions.Check("{{ record('Client', page.params.id).Email }}", Scope, true));
        Assert.Null(PageExpressions.Check("{{ record('Contact', page.params.id, 'CRM') }}", Scope, true));
        Assert.Contains("record's model is written as text", PageExpressions.Check("{{ record(page.params.id, 'c1') }}", Scope, true));
        Assert.Contains("record's model is written as text", PageExpressions.Check("{{ record(' ', 'c1') }}", Scope, true));
        Assert.Contains("record's data source is written as text", PageExpressions.Check("{{ record('Client', 'c1', 3) }}", Scope, true));
        Assert.Contains("record takes 2 to 3 values", PageExpressions.Check("{{ record('Client') }}", Scope, true));
        // Its key is checked as any expression is.
        Assert.Contains("there's no component, data item or variable named nobody", PageExpressions.Check("{{ record('Client', nobody.Id) }}", Scope, true));
    }

    [Fact]
    public void Without_a_reader_a_record_is_null()
        => Assert.Null(Expressions.Expressions.Evaluate("{{ record('Client', 'c1') }}", _ => null));
}
