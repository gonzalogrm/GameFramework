using GF.Core;
using GF.World.Cosmos;
using GF.World.Map;
using Microsoft.Xna.Framework;

namespace MiniCraft;

/// <summary>Relación diplomática entre dos países.</summary>
public enum Relation { War = -2, Rival = -1, Neutral = 0, Friendly = 1, Allied = 2 }

/// <summary>Carácter de un país o facción (0..1 cada eje). Sirve después para rumores, misiones y reacciones.</summary>
public readonly record struct Ethos(float Military, float Commerce, float Science, float Mysticism)
{
    public string Dominant
    {
        get
        {
            float m = MathF.Max(MathF.Max(Military, Commerce), MathF.Max(Science, Mysticism));
            return m == Military ? "militarista" : m == Commerce ? "mercantil" : m == Science ? "tecnocrática" : "mística";
        }
    }
}

public enum LoreFactionKind { Gremio, Orden, Hermandad }

/// <summary>Un país: capital, gobernante, carácter y color (para el mapa). Su territorio es la zona más cercana a su capital (ponderada por Power).</summary>
public sealed record Realm(int Id, string Name, string ShortName, string Ruler, string RulerTitle, string CapitalName, int CapitalX, int CapitalZ,
    float Power, Ethos Ethos, Color Color);

/// <summary>Una facción que cruza fronteras (gremio, orden, hermandad). Influence[i] = peso en el país i (0..1).</summary>
public sealed record LoreFaction(int Id, string Name, LoreFactionKind Kind, string Leader, string Goal, Ethos Ethos, float[] Influence);

/// <summary>
/// Países y facciones de un planeta. Salen SOLO de la semilla (como WorldHistory): no se guardan. Base de las misiones, rumores y reputación.
/// </summary>
public sealed class WorldLore
{
    public static WorldLore Current { get; private set; } = new(Array.Empty<Realm>(), Array.Empty<LoreFaction>(), new Relation[0, 0], null);

    private static readonly (string Prefix, string Title)[] Govs =
    {
        ("Mancomunidad", "Primer Delegado"), ("Directorio", "Director General"), ("Consorcio", "Presidente del Consorcio"), ("Hegemonía", "Hegemón"),
        ("Federación", "Canciller"), ("Protectorado", "Regente"), ("Colectivo", "Portavoz"), ("Imperio", "Emperador"), ("Liga", "Gran Maestre"),
    };
    private static readonly string[] Trades = { "Cartógrafos", "Recicladores", "Mercaderes de Caravana", "Ingenieros de Campo", "Herboristas", "Forjadores" };
    private static readonly string[] Orders = { "Orden del Ojo Abierto", "Orden de los Tres Anillos", "Orden del Meridiano", "Orden de la Lente" };
    private static readonly string[] Brothers = { "Hermandad del Polvo", "Hermandad de la Chatarra", "Hermandad de la Última Señal", "Hermandad del Pozo Seco" };
    private static readonly string[] GuildGoals =
        { "controlar las rutas de caravanas", "acaparar reliquias y venderlas al mejor postor", "mantener abiertos los caminos entre países", "monopolizar el agua y la chatarra útil" };
    private static readonly string[] OrderGoals =
        { "recuperar el saber de las épocas perdidas", "vigilar las ruinas y custodiar sus reliquias", "cartografiar cada rincón del planeta", "impedir que las armas legendarias caigan en malas manos" };
    private static readonly string[] BrotherGoals =
        { "vivir fuera de la ley de los países", "derribar a quien acapara la tecnología", "proteger a los caminantes del yermo", "saquear lo que las ciudades desperdician" };

    private readonly WorldScale? _scale;

    public IReadOnlyList<Realm> Realms { get; }
    public IReadOnlyList<LoreFaction> Factions { get; }
    private readonly Relation[,] _rel;

    private WorldLore(IReadOnlyList<Realm> realms, IReadOnlyList<LoreFaction> factions, Relation[,] rel, WorldScale? scale)
    {
        Realms = realms; Factions = factions; _rel = rel; _scale = scale;
    }

    /// <summary>Genera y activa los países y facciones del planeta. Llamar al abrir el mundo (tras crear el clima).</summary>
    public static WorldLore Apply(ulong seed, WorldScale scale, Func<int, int, bool> isLand, Func<int, int, (int X, int Z)?>? snap = null)
    {
        Current = Generate(seed, scale, isLand, snap);
        Console.WriteLine($"[lore] {Current.Realms.Count} países, {Current.Factions.Count} facciones");
        foreach (var r in Current.Realms) Console.WriteLine($"[lore] {r.Name}: capital {r.CapitalName} ({r.CapitalX}, {r.CapitalZ}), {r.Ethos.Dominant}");
        return Current;
    }

    /// <param name="snap">Opcional: mueve una capital a la ciudad real más adecuada cercana (null = se queda donde está).</param>
    public static WorldLore Generate(ulong seed, WorldScale scale, Func<int, int, bool> isLand, Func<int, int, (int X, int Z)?>? snap = null)
    {
        var rng = new SplitMixRandom(UniverseGenerator.Mix(seed, 0x10E5A11));
        int count = rng.Next(4, 8);
        double typical = Math.Sqrt((double)scale.WidthBlocks * scale.HeightBlocks / count);

        // Capitales: siempre en una CIUDAD REAL (snap devuelve su centro; sin ciudad cerca, otro intento), separadas entre sí.
        // La separación se relaja si cuesta encontrar sitio.
        var caps = new List<(int X, int Z)>();
        for (int i = 0; i < count; i++)
        {
            (int X, int Z)? chosen = null;
            (int X, int Z) last = (rng.Next(scale.WidthBlocks), rng.Next(scale.HeightBlocks / 10, scale.HeightBlocks * 9 / 10));
            for (int attempt = 0; attempt < 400 && chosen == null; attempt++)
            {
                var p = (X: rng.Next(scale.WidthBlocks), Z: rng.Next(scale.HeightBlocks / 10, scale.HeightBlocks * 9 / 10));
                last = p;
                if (!isLand(p.X, p.Z)) continue;
                (int X, int Z) q = p;
                if (snap != null)
                {
                    if (snap(p.X, p.Z) is not { } spot) continue;
                    q = spot;
                }
                double sep = typical * (attempt < 200 ? 0.55 : attempt < 350 ? 0.3 : 0.0);
                bool ok = true;
                foreach (var c in caps)
                {
                    double dx = scale.DeltaX(c.X, q.X), dz = q.Z - c.Z;
                    if (dx * dx + dz * dz <= sep * sep) { ok = false; break; }
                }
                if (ok) chosen = q;
            }
            caps.Add(chosen ?? last);
        }

        var govs = new List<(string, string)>(Govs);
        var realms = new List<Realm>(count);
        for (int i = 0; i < count; i++)
        {
            var (prefix, title) = govs.Count > 0 ? Take(rng, govs) : Govs[rng.Next(Govs.Length)];
            string shortName = UniverseGenerator.MakeName(rng);
            string ruler = UniverseGenerator.MakeName(rng) + " " + UniverseGenerator.MakeName(rng);
            string capital = UniverseGenerator.MakeName(rng);
            var ethos = new Ethos(0.1f + rng.NextFloat() * 0.9f, 0.1f + rng.NextFloat() * 0.9f, 0.1f + rng.NextFloat() * 0.9f, 0.1f + rng.NextFloat() * 0.9f);
            float power = 0.8f + rng.NextFloat() * 0.8f;
            realms.Add(new Realm(i, $"{prefix} de {shortName}", shortName, ruler, title, capital, caps[i].X, caps[i].Z, power, ethos,
                FromHue(i / (float)count + (rng.NextFloat() - 0.5f) * 0.05f)));
        }

        // Relaciones simétricas: los vecinos se llevan peor (más guerras y rivalidades).
        var rel = new Relation[count, count];
        for (int a = 0; a < count; a++)
        {
            rel[a, a] = Relation.Allied;
            for (int b = a + 1; b < count; b++)
            {
                double dx = scale.DeltaX(caps[a].X, caps[b].X), dz = caps[b].Z - caps[a].Z;
                bool near = Math.Sqrt(dx * dx + dz * dz) < typical * 1.6;
                float roll = rng.NextFloat();
                Relation r = near
                    ? roll < 0.18f ? Relation.War : roll < 0.45f ? Relation.Rival : roll < 0.70f ? Relation.Neutral : roll < 0.90f ? Relation.Friendly : Relation.Allied
                    : roll < 0.05f ? Relation.Rival : roll < 0.70f ? Relation.Neutral : roll < 0.90f ? Relation.Friendly : Relation.Allied;
                rel[a, b] = rel[b, a] = r;
            }
        }

        // Facciones transnacionales.
        var trades = new List<string>(Trades); var orders = new List<string>(Orders); var brothers = new List<string>(Brothers);
        var factions = new List<LoreFaction>();
        int fcount = rng.Next(3, 6);
        for (int i = 0; i < fcount; i++)
        {
            var kind = (LoreFactionKind)(i % 3);
            string name, goal;
            switch (kind)
            {
                case LoreFactionKind.Gremio:
                    name = "Gremio de " + (trades.Count > 0 ? Take(rng, trades) : "Oficios");
                    goal = GuildGoals[rng.Next(GuildGoals.Length)];
                    break;
                case LoreFactionKind.Orden:
                    name = orders.Count > 0 ? Take(rng, orders) : "Orden Anónima";
                    goal = OrderGoals[rng.Next(OrderGoals.Length)];
                    break;
                default:
                    name = brothers.Count > 0 ? Take(rng, brothers) : "Hermandad Anónima";
                    goal = BrotherGoals[rng.Next(BrotherGoals.Length)];
                    break;
            }
            int home = rng.Chance(0.6f) ? rng.Next(count) : -1;
            var influence = new float[count];
            for (int r = 0; r < count; r++)
            {
                float u = rng.NextFloat();
                influence[r] = u * u * 0.6f + (r == home ? 0.4f : 0f);
            }
            var ethos = kind switch
            {
                LoreFactionKind.Gremio => new Ethos(0.2f, 0.9f, 0.4f, 0.1f),
                LoreFactionKind.Orden => new Ethos(0.2f, 0.2f, 0.7f, 0.8f),
                _ => new Ethos(0.8f, 0.2f, 0.2f, 0.3f),
            };
            factions.Add(new LoreFaction(i, name, kind, UniverseGenerator.MakeName(rng) + " " + UniverseGenerator.MakeName(rng), goal, ethos, influence));
        }
        return new WorldLore(realms, factions, rel, scale);
    }

    // ------------------------------------------------------------------ consultas

    /// <summary>País que domina esa columna (el de la capital más cercana, ponderada por su poder). null si no hay países.</summary>
    public Realm? RealmAt(int wx, int wz)
    {
        if (_scale == null || Realms.Count == 0) return null;
        Realm? best = null;
        double bestD = double.MaxValue;
        foreach (var r in Realms)
        {
            double dx = _scale.DeltaX(r.CapitalX, wx), dz = wz - r.CapitalZ;
            double d = (dx * dx + dz * dz) / (r.Power * r.Power);
            if (d < bestD) { bestD = d; best = r; }
        }
        return best;
    }

    public Realm? RealmOf(City city) => RealmAt(city.CenterX, city.CenterZ);

    public Relation Between(Realm a, Realm b) => _rel.Length == 0 ? Relation.Neutral : _rel[a.Id, b.Id];

    public static string RelationName(Relation r) => r switch
    {
        Relation.War => "en guerra",
        Relation.Rival => "rivales",
        Relation.Friendly => "amistosos",
        Relation.Allied => "aliados",
        _ => "neutrales",
    };

    // ------------------------------------------------------------------ utilidades

    private static T Take<T>(SplitMixRandom rng, List<T> pool)
    {
        int i = rng.Next(pool.Count);
        var v = pool[i];
        pool.RemoveAt(i);
        return v;
    }

    private static Color FromHue(float h)
    {
        h = ((h % 1f) + 1f) % 1f * 6f;
        int i = (int)h;
        float f = h - i, s = 0.55f, v = 0.85f, p = v * (1f - s), q = v * (1f - s * f), t = v * (1f - s * (1f - f));
        return i switch
        {
            0 => new Color(v, t, p),
            1 => new Color(q, v, p),
            2 => new Color(p, v, t),
            3 => new Color(p, q, v),
            4 => new Color(t, p, v),
            _ => new Color(v, p, q),
        };
    }
}
