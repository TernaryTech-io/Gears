using Ternary.Data.Conversion.Extensions;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.ApiBuilder;

/// <summary>
/// Where an environment's app API serves a model: <c>api/{interface}/{model}</c>, after
/// <c>/{environment}/</c> for Api Keys or <c>/apps/{environment}/{stub}/</c> for the app's own pages.
/// <c>{interface}</c> names the data source in the project: the project's base interface (named
/// after the project: <c>IOnlineShop</c> → <c>online-shop</c>), or an External Data Source's
/// (<c>ICRMDatabase</c> → <c>crm-database</c>, by its words, so an acronym stays one).
/// Ternary.Data.Api and Gears' proxy match both names ignoring case and dashes, so this is the
/// form people are shown: the runtime, the API documentation and the Studio use it.
/// </summary>
public static class ApiRoutes
{
    /// <summary>A record interface's part of the address: <c>IOnlineShop</c> → <c>online-shop</c>.</summary>
    public static string Segment(string recordInterface)
    {
        var name = recordInterface.Length > 1 && recordInterface[0] == 'I' && char.IsUpper(recordInterface[1]) ? recordInterface[1..] : recordInterface;
        return ModelMapper.DisplayName(name).ToLowerInvariant().Replace(' ', '-');
    }

    /// <summary>The record interface <paramref name="model"/> implements: its External Data Source's, or the project's.</summary>
    public static string InterfaceOf(ModelDocument document, RecordModel model)
        => model.Source is { } source ? ExternalDataSources.InterfaceName(source) : model.Interface ?? document.Interface ?? "I";

    /// <summary>A model's part of the address: <c>OrderLine</c> → <c>order-line</c>.</summary>
    public static string ModelSegment(string model) => model.ToKebabCase();

    /// <summary>Where the API serves <paramref name="model"/>: <c>api/{interface}/{model}</c>.</summary>
    public static string Of(ModelDocument document, RecordModel model)
        => $"api/{Segment(InterfaceOf(document, model))}/{ModelSegment(model.Name)}";
}
