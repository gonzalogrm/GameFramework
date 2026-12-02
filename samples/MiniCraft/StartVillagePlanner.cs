using GF.Core;
using GF.World.Map;

namespace MiniCraft;

/// <summary>
/// La ALDEA INICIAL: un sitio fijo (sale de la semilla) donde SIEMPRE empieza una partida nueva. Se busca por muestreo del clima, sin generar chunks, en
/// terreno llano, en tierra y de bioma templado. La planificación de ciudades (CityPlanner) la usa como ciudad principal de su celda; así se construye
/// y se puebla como cualquier otra (con mercader y alcalde: no es un poblado satélite).
/// </summary>
internal static class StartVillagePlanner
{
    public static City? Plan(int seed, MiniCraftClimate climate, WorldScale scale, TerrainColumnCache columns, CityOptions o, int worldHeight)
    {
        var type = CityTypes.All[0];   // aldea
        var rng = new SplitMixRandom(Hashing.Combine(seed, 0, 0x57A47, 0));
        int cellsX = Math.Max(1, scale.WidthBlocks / o.CellSize), cellsZ = Math.Max(1, scale.HeightBlocks / o.CellSize);
        int minGround = climate.SeaLevel + climate.Settings.BeachHeight + 1;
        int zLo = cellsZ >= 5 ? cellsZ / 5 : 0, zHi = cellsZ >= 5 ? cellsZ * 4 / 5 : cellsZ;   // lejos de los polos si se puede

        for (int attempt = 0; attempt < 800; attempt++)
        {
            int radius = Math.Max(34, (int)(rng.Next(o.MinRadius, o.MaxRadius + 1) * type.RadiusScale * 1.4));
            double ext = radius * (1 + type.Irregularity);
            int m = (int)ext + o.ReserveMargin, span = o.CellSize - 2 * m;
            if (span <= 0) return null;

            int cx = rng.Next(cellsX), cz = zHi > zLo ? rng.Next(zLo, zHi) : zLo;
            int x = cx * o.CellSize + m + rng.Next(span), z = cz * o.CellSize + m + rng.Next(span);

            ushort biome = climate.Classify(climate.Sample(x, z));
            bool temperate = biome == Biomes.Plains || biome == Biomes.Forest || biome == Biomes.Savanna || biome == Biomes.Taiga;
            if (attempt < 600 && !temperate) continue;                   // al final se admite cualquier bioma de tierra firme
            if (biome == Biomes.Ocean || biome == Biomes.Beach) continue;

            int maxSlope = attempt < 400 ? o.MaxSlope : o.MaxSlope + 6;   // y un desnivel algo mayor
            if (!IsLevel(climate, x, z, radius, minGround, maxSlope, out int y)) continue;
            int floors = Math.Min(Math.Min(o.MaxFloors, type.FloorsCap), (worldHeight - 3 - y) / 4);
            if (floors < 1) continue;

            var style = CityStyles.For(biome, new SplitMixRandom(Hashing.Combine(seed, cx, 0x57A48, cz))) with { Walls = false };
            var sr = new SplitMixRandom(Hashing.Combine(seed, cx, 0x57A49, cz));
            var shape = new CityShape(sr.NextFloat() * 6.2832, sr.NextFloat() * 6.2832, sr.NextFloat() * 6.2832);
            var lr = new SplitMixRandom(Hashing.Combine(seed, cx, 0x57A4A, cz));
            var layout = new CityLayout(lr.Next(24, 29), lr.Next(24, 29), lr.Next(3, 6), lr.Next(3, 7));
            ulong h = Hashing.Combine(seed, cx, 0x57A4B, cz);
            if (o.Log) Console.WriteLine($"[aldea inicial] celda ({cx},{cz}): centro x {x} z {z}, radio {radius}, suelo {y}, estilo {style.Name}");
            return new City((int)(h ^ (h >> 32)), x, z, radius, y, floors, style, layout, type, shape, WorldHeight: worldHeight)
            {
                OriginalHeight = (px, pz) => columns.HeightAt(px, pz),
            };
        }
        return null;
    }

    /// <summary>Mismo criterio que CityPlanner.TryLevel: todo en tierra y con poco desnivel.</summary>
    private static bool IsLevel(MiniCraftClimate climate, int cx, int cz, int radius, int minGround, int maxSlope, out int groundY)
    {
        const int Step = 12;
        int min = int.MaxValue, max = int.MinValue, count = 0;
        long sum = 0;
        groundY = 0;
        for (int dz = -radius; dz <= radius; dz += Step)
        for (int dx = -radius; dx <= radius; dx += Step)
        {
            if (dx * dx + dz * dz > radius * radius) continue;
            int h = MiniCraftClimate.ToBlockHeight(climate.Sample(cx + dx, cz + dz).Height);
            if (h < minGround) return false;
            min = Math.Min(min, h); max = Math.Max(max, h);
            if (max - min > maxSlope) return false;
            sum += h; count++;
        }
        if (count == 0) return false;
        groundY = (int)Math.Round(sum / (double)count);
        return true;
    }
}
