using GF.Core;
using GF.World;
using GF.World.Voxel;

namespace MiniCraft;

/// <summary>
/// Dirección libre para las entidades que se mueven "a ciegas" (huir, retirarse, retroceder, pasear): comprueba que delante haya suelo y paso (sin pared, sin vacío)
/// y, si la dirección deseada está tapada, prueba ángulos cada vez más abiertos a ambos lados. Un escalón de 1 bloque cuenta como paso (las entidades lo suben solas).
/// Coordenadas LOCALES al jugador, las de los chunks cargados.
/// </summary>
internal static class Steering
{
    private static readonly double[] Angles = { 0.0, 0.6, -0.6, 1.2, -1.2, 1.9, -1.9 };   // radianes respecto a la dirección deseada

    private static bool Walkable(World<ushort> world, BlockTable table, double x, double y, double z)
    {
        int cx = IntMath.FloorToInt(x), cy = IntMath.FloorToInt(y + 0.1), cz = IntMath.FloorToInt(z);
        bool Solid(int yy) => table.Defs[world.GetCell(new CellCoord(cx, yy, cz))].Solid;
        if (Solid(cy)) return !Solid(cy + 1) && !Solid(cy + 2);   // escalón de 1 bloque, con hueco encima
        if (Solid(cy + 1)) return false;                          // techo bajo
        for (int d = 1; d <= 3; d++) if (Solid(cy - d)) return true;   // suelo (se admite bajar hasta 3)
        return false;                                              // vacío
    }

    /// <summary>¿Hay paso en la dirección (dx, dz) a 1 y a 2 bloques?</summary>
    public static bool Open(World<ushort> world, BlockTable table, Vec3d from, double dx, double dz)
    {
        double len = Math.Sqrt(dx * dx + dz * dz);
        if (len < 1e-6) return true;
        dx /= len; dz /= len;
        return Walkable(world, table, from.X + dx * 0.9, from.Y, from.Z + dz * 0.9) &&
               Walkable(world, table, from.X + dx * 1.8, from.Y, from.Z + dz * 1.8);
    }

    /// <summary>La dirección libre más cercana a (dx, dz), normalizada. false si está rodeado (no hay ninguna).</summary>
    public static bool Pick(World<ushort> world, BlockTable table, Vec3d from, double dx, double dz, out double ox, out double oz)
    {
        double len = Math.Sqrt(dx * dx + dz * dz);
        ox = oz = 0.0;
        if (len < 1e-6) return false;
        dx /= len; dz /= len;
        foreach (double a in Angles)
        {
            double c = Math.Cos(a), s = Math.Sin(a);
            double rx = dx * c - dz * s, rz = dx * s + dz * c;
            if (!Open(world, table, from, rx, rz)) continue;
            ox = rx; oz = rz;
            return true;
        }
        return false;
    }
}
