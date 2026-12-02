using GF.Core;
using GF.World.Cosmos;

namespace MiniCraft;

/// <summary>Nombre de una ciudad: sale de su Id (determinista, no se guarda).</summary>
public static class CityNames
{
    public static string Of(City c) =>
        UniverseGenerator.MakeName(new SplitMixRandom(UniverseGenerator.Mix((ulong)(uint)c.Id, 0xC17A9E)));

    /// <summary>"Pueblo de Kavel", "Capital de Rithon"...</summary>
    public static string Title(City c)
    {
        string kind = c.Hamlet ? "aldea" : c.Type.Name;
        return $"{char.ToUpperInvariant(kind[0])}{kind[1..]} de {Of(c)}";
    }
}
