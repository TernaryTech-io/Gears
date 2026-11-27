using System.Text.RegularExpressions;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Ai;

/// <summary>
/// The checks an AI change goes through (AI-Studio-Plan step 2): the Studio's own, with what's
/// wrong said by name rather than by place (<c>Job.Due</c>, not <c>models[2].properties[1]</c>),
/// so the model can find and fix it.
/// </summary>
public static partial class AiChecks
{
    /// <summary>What's wrong with the draft's model document.</summary>
    public static IReadOnlyList<string> Model(AiDraft draft) => Model(draft.Model, draft.Project.Provider);

    /// <summary>What's wrong with <paramref name="document"/> on <paramref name="provider"/>.</summary>
    public static IReadOnlyList<string> Model(ModelDocument document, Ternary.Data.DataSourceProvider provider)
        => [.. ModelMapper.Validate(document, provider).Select(i => Describe(document, i)).Distinct()];

    /// <summary>An issue, its place said by the names it points at.</summary>
    public static string Describe(ModelDocument document, ModelIssue issue)
    {
        var place = Place(document, issue.Path);
        return string.IsNullOrEmpty(place) ? issue.Message : $"{place}: {issue.Message}";
    }

    private static string Place(ModelDocument document, string path)
    {
        List<string> names = [];
        RecordModel? model = null;
        foreach (Match part in PathPart().Matches(path))
        {
            var (list, index) = (part.Groups[1].Value, int.Parse(part.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
            switch (list)
            {
                case "models" when index < document.Models.Count:
                    model = document.Models[index];
                    names.Add(model.Name);
                    break;
                case "datasets" when index < document.Datasets.Count:
                    names.Add(document.Datasets[index].Name);
                    break;
                case "properties" when model is not null && index < model.Properties.Count:
                    names.Add(model.Properties[index].Name);
                    break;
                case "relations" when model is not null && index < model.Relations.Count:
                    names.Add(model.Relations[index].Name);
                    break;
            }
        }
        return string.Join('.', names);
    }

    [GeneratedRegex(@"(\w+)\[(\d+)\]")]
    private static partial Regex PathPart();
}
