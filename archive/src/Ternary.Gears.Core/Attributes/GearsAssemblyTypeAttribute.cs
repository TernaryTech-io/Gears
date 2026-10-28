namespace Ternary.Gears;

[AttributeUsage(AttributeTargets.Assembly)]
public class GearsAssemblyAttribute : Attribute
{
    private readonly GearsAssemblyType _assemblyType;
    public GearsAssemblyType AssemblyType => _assemblyType;
    public GearsAssemblyAttribute(GearsAssemblyType type)
    {
        _assemblyType = type;
    }
}

public enum GearsAssemblyType
{
    Core,
    Worker,
    Connector,
    Processor,
    Implementation,
    GeneratedCode,
    Utility
}
