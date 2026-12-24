namespace Sarunio.Core.Tests;

/// <summary>Test classes that load real models run one after another, so they do not slow each other down.</summary>
[CollectionDefinition(Name)]
public sealed class RealModels
{
    public const string Name = "Real models";
}
