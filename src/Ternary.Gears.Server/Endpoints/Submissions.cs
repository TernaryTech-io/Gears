using Microsoft.AspNetCore.WebUtilities;
using Ternary.Gears.Pages;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>
/// A form people who only view may submit (Authentication plan AU11, <see cref="SubmitRules"/>),
/// named by the page or module it's on and its id: on the app's API as the
/// <see cref="Header"/> header (<c>page=…&amp;component=…</c>, or <c>module=…</c>), and on an
/// upload as the same query values. The caller must be able to open the page or use the module.
/// </summary>
internal static class Submissions
{
    /// <summary>The header naming the form a record is created with.</summary>
    public const string Header = "X-Gears-Form";

    /// <summary>Where a form is: its page or module, and its id.</summary>
    public sealed record Where(string? Page, string? Module, string Component);

    /// <summary>The form named in <paramref name="text"/> (<c>page=…&amp;component=…</c>); <see langword="null"/> when it names none.</summary>
    public static Where? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        var values = QueryHelpers.ParseQuery(text.StartsWith('?') ? text : "?" + text);
        string? Value(string key) => values.TryGetValue(key, out var v) && v.Count == 1 && v[0] is { Length: > 0 } s ? s : null;
        return Value("component") is { } component && (Value("page") is not null ^ Value("module") is not null)
            ? new Where(Value("page"), Value("module"), component) : null;
    }

    /// <summary>The form, and its data item, when the caller may open where it is and people who only view may submit it.</summary>
    /// <exception cref="GearsException">No such page, module or form, or it isn't theirs to submit.</exception>
    public static async Task<(PageComponent Form, DataItem Item)> FormAsync(ProjectAccess access, EnvironmentSlug environment, Where where, HttpContext context,
        CancellationToken token)
    {
        PageDocument page;
        if (where.Module is { } module)
        {
            if (!await PageEndpoints.UsesModuleAsync(access, environment, module, context.RequestServices.GetRequiredService<PageService>(), context, token))
                throw new GearsException(GearsError.NotFound, $"There's no module named {module} in {environment}.");
            page = (await context.RequestServices.GetRequiredService<ModuleService>().InAsync(access.Project, environment, token))
                .FirstOrDefault(m => string.Equals(m.Name, module, StringComparison.OrdinalIgnoreCase))?.AsPage()
                ?? throw new GearsException(GearsError.NotFound, $"There's no module named {module} in {environment}.");
        }
        else
        {
            if (!(await PageEndpoints.OpensAsync(access, environment, context, token))(where.Page!))
                throw new GearsException(GearsError.NotFound, $"There's no page named {where.Page} in {environment}.");
            page = await context.RequestServices.GetRequiredService<PageService>().PageInAsync(access.Project, environment, where.Page!, token);
        }
        var form = SubmitRules.Form(page, where.Component);
        var item = SubmitRules.Item(form) is { } name ? PageService.FindDataItem(page, name, form.Name, environment).Item
            : throw new GearsException(GearsError.Validation, $"{form.Name} reads no record item.");
        return (form, item);
    }
}
