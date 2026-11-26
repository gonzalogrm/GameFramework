using GF.Core;
using GF.World;
using GF.World.Voxel;

namespace MiniCraft;

/// <summary>
/// Hora del día para la IA, sin depender del ciclo: se deduce del color del horizonte (MiniCraftGame.SkyColor, que el ciclo día/noche actualiza cada frame),
/// con histéresis para que no parpadee al amanecer y al ocaso.
/// </summary>
public static class AiClock
{
    private static bool _night;

    public static bool IsNight
    {
        get
        {
            var c = MiniCraftGame.SkyColor;
            float lum = (0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B) / 255f;
            if (_night && lum > 0.30f) _night = false;
            else if (!_night && lum < 0.22f) _night = true;
            return _night;
        }
    }
}

public readonly record struct NoiseEvent(long Seq, double Time, Vec3d Pos, float Radius, long Source, int Faction = 0);

/// <summary>
/// Ruidos del mundo: golpes, picar, bolas de fuego... Quien los provoca llama a Emit (posición canónica, X envuelta) y las entidades con oído los reciben
/// la próxima vez que perciben. Anillo de 32 ruidos recientes; un ruido caduca a los 2 s. Solo hilo principal.
/// </summary>
public static class AiNoise
{
    public const int Capacity = 32;
    private static readonly NoiseEvent[] Ring = new NoiseEvent[Capacity];
    private static long _seq;

    public static double Now => Environment.TickCount64 / 1000.0;
    /// <summary>Número de ruidos emitidos hasta ahora (el siguiente tendrá este número).</summary>
    public static long Sequence => _seq;

    public static void Clear() { _seq = 0; Array.Clear(Ring); }

    /// <param name="radius">Distancia (bloques) hasta la que se oye.</param>
    /// <param name="source">Id de la entidad que lo provoca (no se oye a sí misma); -1 = el jugador u otra cosa.</param>
    /// <param name="faction">Si no es 0, solo lo atienden los enemigos de esa facción (gritos de alerta y de ayuda); las criaturas pacíficas lo oyen igual.</param>
    public static void Emit(Vec3d pos, float radius, long source = -1, int faction = 0)
    {
        Ring[_seq % Capacity] = new NoiseEvent(_seq, Now, pos, radius, source, faction);
        _seq++;
    }

    public static bool TryGet(long seq, out NoiseEvent noise)
    {
        noise = Ring[seq % Capacity];
        return seq >= 0 && seq < _seq && noise.Seq == seq;
    }

    /// <summary>Línea de visión: ningún bloque opaco entre los dos puntos (muestrea cada medio bloque). Los sprites y las hojas no tapan.</summary>
    public static bool CanSee(World<ushort> world, BlockTable table, Vec3d from, Vec3d to)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y, dz = to.Z - from.Z;
        double len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (len < 1.0) return true;
        int steps = (int)(len / 0.5);
        for (int i = 1; i < steps; i++)
        {
            double t = (double)i / steps;
            var cell = new CellCoord(IntMath.FloorToInt(from.X + dx * t), IntMath.FloorToInt(from.Y + dy * t), IntMath.FloorToInt(from.Z + dz * t));
            if (table.Opaque[world.GetCell(cell)]) return false;
        }
        return true;
    }
}
