using GF.Core;
using GF.World.Cosmos;
using GF.World.Entities;

namespace MiniCraft;

public enum Profession { Hortelano, Panadero, Tejedor, Chatarrero, Cazador, Lenador, Pastor, Curandero, Albanil, Posadero, Aguador, Mensajero }
public enum Temperament { Amable, Hosco, Curioso, Asustadizo, Parlanchin, Codicioso, Valiente, Melancolico }
public enum AgeGroup { Joven, Adulto, Anciano }
/// <summary>Dónde trabaja: en la plaza, en un taller, en las afueras de la ciudad o en su propia casa.</summary>
public enum WorkPlace { Plaza, Taller, Afueras, Casa }

/// <summary>Quién es un aldeano: oficio, carácter, edad, su casa y su puesto de trabajo (coordenadas absolutas de bloque).</summary>
public sealed record VillagerIdentity(Profession Profession, Temperament Temperament, AgeGroup Age, int HomeX, int HomeZ, int WorkX, int WorkZ);

/// <summary>
/// Vida de los aldeanos de las ciudades: identidad (guardada en Entity.Tag, "vil|..."), casa real (la puerta de un edificio), puesto de trabajo y rutina.
/// De día trabajan cerca de su puesto; de noche vuelven a su casa y duermen (lo hace AiBrain con m.Home). Comparten apellido los de una misma casa.
/// </summary>
public static class VillagerLife
{
    private const string Prefix = "vil|";

    private static readonly (string Title, WorkPlace Place, int Weight)[] Jobs =
    {
        ("Hortelano", WorkPlace.Afueras, 18), ("Panadero", WorkPlace.Taller, 10), ("Tejedor", WorkPlace.Casa, 8), ("Chatarrero", WorkPlace.Afueras, 8),
        ("Cazador", WorkPlace.Afueras, 8), ("Leñador", WorkPlace.Afueras, 8), ("Pastor", WorkPlace.Afueras, 8), ("Curandero", WorkPlace.Casa, 6),
        ("Albañil", WorkPlace.Taller, 8), ("Posadero", WorkPlace.Plaza, 6), ("Aguador", WorkPlace.Plaza, 6), ("Mensajero", WorkPlace.Plaza, 6),
    };

    // Los edificios de una ciudad (se calculan una vez por ciudad; solo hilo principal).
    private static readonly Dictionary<int, List<CityLandmark>> Marks = new();

    private static List<CityLandmark> MarksOf(City c)
    {
        if (!Marks.TryGetValue(c.Id, out var list)) Marks[c.Id] = list = CityStage.Landmarks(c);
        return list;
    }

    public static string TitleOf(Profession p) => Jobs[(int)p].Title;

    // ------------------------------------------------------------------ asignación

    /// <summary>Da identidad a un aldeano recién creado: nombre y apellido, oficio (su "especie"), carácter, edad, casa y puesto de trabajo.</summary>
    public static VillagerIdentity Assign(Entity e, City city, SplitMixRandom rng)
    {
        var marks = MarksOf(city);
        var homes = marks.Where(m => m.Role != "workshop").ToList();
        int hx, hz;
        string family;
        if (homes.Count > 0)
        {
            var h = homes[rng.Next(homes.Count)];
            hx = city.CenterX + h.Rx; hz = city.CenterZ + h.Rz;
            family = UniverseGenerator.MakeName(new SplitMixRandom(Hashing.Combine(city.Id, h.Cx, 0xFA41, h.Cz)));   // una casa, una familia
        }
        else
        {
            (hx, hz) = PlazaSpot(city, rng);
            family = UniverseGenerator.MakeName(rng);
        }

        int total = 0;
        foreach (var j in Jobs) total += j.Weight;
        int roll = rng.Next(total), pick = 0;
        for (; pick < Jobs.Length - 1; pick++) { roll -= Jobs[pick].Weight; if (roll < 0) break; }

        var (wx, wz) = WorkSpot(city, marks, Jobs[pick].Place, hx, hz, rng);
        int ageRoll = rng.Next(100);
        var age = ageRoll < 25 ? AgeGroup.Joven : ageRoll < 80 ? AgeGroup.Adulto : AgeGroup.Anciano;
        var id = new VillagerIdentity((Profession)pick, (Temperament)rng.Next(Enum.GetValues<Temperament>().Length), age, hx, hz, wx, wz);

        e.Set("name", $"{UniverseGenerator.MakeName(rng)} {family}");
        e.Set("species", Jobs[pick].Title);   // el Label pasa a ser "Panadero Marta Kavel"
        if (age == AgeGroup.Anciano) e.Speed *= 0.7;
        else if (age == AgeGroup.Joven) e.Speed *= 1.1;
        e.Tag = Encode(id);
        return id;
    }

    private static (int X, int Z) PlazaSpot(City city, SplitMixRandom rng)
    {
        double a = rng.NextFloat() * Math.PI * 2, r = 4 + rng.NextFloat() * 5;
        return (city.CenterX + (int)(Math.Cos(a) * r), city.CenterZ + (int)(Math.Sin(a) * r));
    }

    private static (int X, int Z) WorkSpot(City city, List<CityLandmark> marks, WorkPlace place, int hx, int hz, SplitMixRandom rng)
    {
        switch (place)
        {
            case WorkPlace.Casa: return (hx, hz);
            case WorkPlace.Taller:
            {
                var shops = marks.Where(m => m.Role == "workshop").ToList();
                if (shops.Count == 0) return PlazaSpot(city, rng);
                var w = shops[rng.Next(shops.Count)];
                return (city.CenterX + w.Rx, city.CenterZ + w.Rz);
            }
            case WorkPlace.Afueras:
            {
                double a = rng.NextFloat() * Math.PI * 2, c = Math.Cos(a), s = Math.Sin(a);
                double bound = city.BoundaryRadius((int)(c * 100), (int)(s * 100)), r = bound * (0.55 + 0.25 * rng.NextFloat());
                return (city.CenterX + (int)(c * r), city.CenterZ + (int)(s * r));
            }
            default: return PlazaSpot(city, rng);
        }
    }

    // ------------------------------------------------------------------ lectura

    private static string Encode(VillagerIdentity v) =>
        $"{Prefix}{(int)v.Profession}|{(int)v.Temperament}|{(int)v.Age}|{v.HomeX}|{v.HomeZ}|{v.WorkX}|{v.WorkZ}";

    /// <summary>La identidad de un aldeano, o null si no tiene (aldeanos antiguos, animales, enemigos...).</summary>
    public static VillagerIdentity? Of(Entity e)
    {
        var t = e.Tag;
        if (t == null || !t.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var p = t[Prefix.Length..].Split('|');
        if (p.Length != 7) return null;
        var n = new int[7];
        for (int i = 0; i < 7; i++) if (!int.TryParse(p[i], out n[i])) return null;
        if ((uint)n[0] >= (uint)Jobs.Length || (uint)n[1] >= (uint)Enum.GetValues<Temperament>().Length || (uint)n[2] > 2u) return null;
        return new VillagerIdentity((Profession)n[0], (Temperament)n[1], (AgeGroup)n[2], n[3], n[4], n[5], n[6]);
    }

    /// <summary>Texto para el inspector (vacío si no tiene identidad).</summary>
    public static string Describe(Entity e)
    {
        if (Of(e) is not { } v) return "";
        return $"Oficio: {Jobs[(int)v.Profession].Title} | Carácter: {v.Temperament.ToString().ToLowerInvariant()} | Edad: {v.Age.ToString().ToLowerInvariant()}\n" +
               $"Casa: {v.HomeX}, {v.HomeZ} | Trabajo: {v.WorkX}, {v.WorkZ}";
    }

    // ------------------------------------------------------------------ rutina (la usa AiBrain)

    /// <summary>Al iniciar su IA: su hogar pasa a ser SU casa (de noche vuelve a ella) y el carácter ajusta su personalidad.</summary>
    internal static void ApplyIdentity(Entity e, AiMind m)
    {
        if (Of(e) is not { } v) return;
        m.Home = new Vec3d(v.HomeX + 0.5, e.Position.Y, v.HomeZ + 0.5);
        m.HasHome = true;
        switch (v.Temperament)
        {
            case Temperament.Asustadizo: m.Courage *= 0.3f; break;
            case Temperament.Valiente: m.Courage = 0.7f + 0.3f * m.Courage; break;
            case Temperament.Curioso: m.Curiosity = 0.7f + 0.3f * m.Curiosity; break;
            case Temperament.Parlanchin: m.Sociability = 0.8f + 0.2f * m.Sociability; break;
            case Temperament.Hosco: m.Sociability *= 0.3f; break;
            case Temperament.Melancolico: m.Laziness = 0.7f + 0.3f * m.Laziness; break;
        }
        if (v.Profession == Profession.Posadero) m.NightOwl = true;
    }

    /// <summary>De día, a veces va a su puesto de trabajo (y se queda por allí). null = que haga lo de siempre (pasear, descansar...).</summary>
    internal static Vec3d? WorkGoal(Entity e, Random rng)
    {
        if (AiClock.IsNight || Of(e) is not { } v || rng.NextDouble() > 0.6) return null;
        return new Vec3d(v.WorkX + 0.5 + (rng.NextDouble() - 0.5) * 6.0, e.Position.Y, v.WorkZ + 0.5 + (rng.NextDouble() - 0.5) * 6.0);
    }
}
