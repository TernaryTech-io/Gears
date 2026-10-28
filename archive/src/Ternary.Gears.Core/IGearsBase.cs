using System.Reflection;
using Ternary.Data;
using Ternary.Gears;

[assembly: GearsAssembly(GearsAssemblyType.Core)]

namespace Ternary.Gears;

public interface IGearsBase : ITernaryData
{   
    public static List<Type> GetGearsTypes()
    {
        List<Type> types = [];
        GetGearsAssemblies()
            .ForEach(a =>
            {
                types.AddRange(a.GetTypes());

            });
        return types;
    }
    private static List<Assembly> GetGearsAssemblies() =>
        AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.GetCustomAttribute<GearsAssemblyAttribute>() != null).ToList();
}