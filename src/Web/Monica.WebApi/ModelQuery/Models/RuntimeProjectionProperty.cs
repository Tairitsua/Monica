namespace Monica.WebApi.ModelQuery.Models;

/// <summary>Describes one named CLR property in an ordered runtime projection.</summary>
/// <param name="Name">The exact property name, which must not be blank.</param>
/// <param name="Type">The declared CLR property type, accessible to the emitted public row class.</param>
public readonly record struct RuntimeProjectionProperty(string Name, Type Type);
