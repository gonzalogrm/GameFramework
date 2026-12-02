using GF.World.Map;

namespace MiniCraft;

/// <summary>Búsqueda de ciudades reales alrededor de un punto (recorre las celdas de 1024 bloques del planificador).</summary>
public static class CityFinder
{
    private const int Cell = 1024;

    /// <summary>La ciudad aceptada más cercana a (wx, wz) dentro de cellRadius celdas. null si no hay.</summary>
    public static City? Nearest(CityPlanner planner, WorldScale scale, int wx, int wz, int cellRadius, Func<City, bool> accept)
    {
        City? best = null;
        double bestD = double.MaxValue;
        for (int dz = -cellRadius; dz <= cellRadius; dz++)
        for (int dx = -cellRadius; dx <= cellRadius; dx++)
            foreach (var c in planner.CitiesAt(wx + dx * Cell, wz + dz * Cell))
            {
                if (!accept(c)) continue;
                double ddx = scale.DeltaX(wx, c.CenterX), ddz = c.CenterZ - wz, d = ddx * ddx + ddz * ddz;
                if (d < bestD) { bestD = d; best = c; }
            }
        return best;
    }

    /// <summary>Sitio de capital: la ciudad grande habitada más cercana (o cualquier ciudad no aldea). null = dejar la capital donde está.</summary>
    public static (int X, int Z)? CapitalSpot(CityPlanner planner, WorldScale scale, int x, int z)
    {
        var c = Nearest(planner, scale, x, z, 1, c => !c.Abandoned && !c.Hamlet && c.Type.Name is "ciudad" or "capital")
             ?? Nearest(planner, scale, x, z, 1, c => !c.Abandoned && !c.Hamlet);
        return c == null ? null : (c.CenterX, c.CenterZ);
    }
}
