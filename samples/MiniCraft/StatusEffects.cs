using GF.World.Entities;
using GF.World.Events;
using Microsoft.Xna.Framework;

namespace MiniCraft;

/// <summary>
/// Efectos de estado temporales, para el jugador y para las entidades:
///   Slow    ralentiza (Amount = factor de velocidad 0..1).
///   Stun    aturde: quieto, sin actuar.
///   Burn    quemadura: Amount de daño por segundo (ignora la armadura).
///   Poison  veneno: Amount de daño por segundo (ignora la armadura).
///   Shield  escudo: Amount = puntos de daño que absorbe antes de agotarse.
///   Terror  miedo mental: la entidad huye despavorida; el jugador se mueve más despacio.
/// Un efecto se renueva mientras se vuelve a aplicar (manda el más fuerte) y expira solo. No toca los datos guardados de la entidad. Los efectos con daño pasan
/// por el EventHub (tipos "quemadura" y "veneno", derivados de "daño"). NpcSystem llama a Process cada frame.
/// </summary>
public enum StatusKind { Slow, Stun, Burn, Poison, Shield, Terror }

public static class StatusEffects
{
    private sealed class Effect
    {
        public StatusKind Kind;
        public float Amount, Tick;
        public double Until;
        public Entity? Target;   // null = el jugador
        public object? Source;
        public bool Notified;
    }

    public static readonly EventKind BurnDamage = GameEvents.Damage.Derive("quemadura");
    public static readonly EventKind PoisonDamage = GameEvents.Damage.Derive("veneno");

    private const long PlayerId = -1;
    private static readonly Dictionary<(long, StatusKind), Effect> Effects = new();
    private static readonly List<Effect> Scratch = new();
    private static double _now;
    private static EventHub? _registered;

    // ------------------------------------------------------------------ aplicar

    public static void Apply(Entity e, StatusKind kind, float amount, double seconds, object? source = null)
    {
        if (kind is StatusKind.Burn or StatusKind.Poison && !GasZone.Susceptible(e)) return;   // cofres y mojones no arden
        Add(e.Id, e, kind, amount, seconds, source);
    }

    public static void ApplyPlayer(StatusKind kind, float amount, double seconds, object? source = null) =>
        Add(PlayerId, null, kind, amount, seconds, source);

    public static void SlowPlayer(float factor, double seconds) => ApplyPlayer(StatusKind.Slow, factor, seconds);
    public static void SlowEntity(Entity e, float factor, double seconds) => Apply(e, StatusKind.Slow, factor, seconds);

    private static void Add(long id, Entity? target, StatusKind kind, float amount, double seconds, object? source)
    {
        var key = (id, kind);
        if (Effects.TryGetValue(key, out var old) && _now < old.Until)
        {
            // Se renueva: manda el más fuerte (lentitud: el menor factor; el resto: el mayor) y dura lo más largo.
            old.Amount = kind == StatusKind.Slow ? MathF.Min(old.Amount, amount) : MathF.Max(old.Amount, amount);
            old.Until = Math.Max(old.Until, _now + seconds);
            if (source != null) old.Source = source;
            return;
        }
        Effects[key] = new Effect { Kind = kind, Amount = amount, Until = _now + seconds, Target = target, Source = source };
    }

    // ------------------------------------------------------------------ consultas

    private static Effect? Active(long id, StatusKind kind) =>
        Effects.Count > 0 && Effects.TryGetValue((id, kind), out var f) && _now < f.Until ? f : null;

    public static bool Has(Entity e, StatusKind kind) => Active(e.Id, kind) != null;
    public static bool PlayerHas(StatusKind kind) => Active(PlayerId, kind) != null;
    public static bool IsStunned(Entity e) => Has(e, StatusKind.Stun);

    /// <summary>Multiplicador de la velocidad del jugador (1 = normal; 0 = aturdido).</summary>
    public static float PlayerSpeedFactor
    {
        get
        {
            if (Effects.Count == 0) return 1f;
            if (Active(PlayerId, StatusKind.Stun) != null) return 0f;
            float f = Active(PlayerId, StatusKind.Slow)?.Amount ?? 1f;
            if (Active(PlayerId, StatusKind.Terror) != null) f = MathF.Min(f, 0.6f);
            return f;
        }
    }

    /// <summary>Multiplicador de la velocidad de una entidad (1 = normal; 0 = aturdida).</summary>
    public static float SpeedFactor(Entity e)
    {
        if (Effects.Count == 0) return 1f;
        if (Active(e.Id, StatusKind.Stun) != null) return 0f;
        return Active(e.Id, StatusKind.Slow)?.Amount ?? 1f;
    }

    /// <summary>El escudo absorbe daño antes que la vida. Devuelve el daño que pasa (e = null: el jugador).</summary>
    public static float Absorb(Entity? e, float amount)
    {
        long id = e?.Id ?? PlayerId;
        var f = Active(id, StatusKind.Shield);
        if (f == null) return amount;
        float absorbed = MathF.Min(f.Amount, amount);
        f.Amount -= absorbed;
        if (f.Amount <= 0.001f) Effects.Remove((id, StatusKind.Shield));
        return amount - absorbed;
    }

    /// <summary>Tiñe el color de una entidad según sus efectos (aturdida: amarillo, ardiendo: naranja, envenenada: verde, aterrada: violeta, con escudo: azul).</summary>
    public static Color Tint(Entity e, Color c)
    {
        if (Effects.Count == 0) return c;
        if (Has(e, StatusKind.Stun)) c = Color.Lerp(c, new Color(255, 235, 90), 0.5f);
        if (Has(e, StatusKind.Burn)) c = Color.Lerp(c, new Color(255, 120, 30), 0.5f);
        if (Has(e, StatusKind.Poison)) c = Color.Lerp(c, new Color(110, 230, 60), 0.4f);
        if (Has(e, StatusKind.Terror)) c = Color.Lerp(c, new Color(170, 90, 230), 0.45f);
        if (Has(e, StatusKind.Shield)) c = Color.Lerp(c, new Color(90, 170, 255), 0.35f);
        return c;
    }

    // ------------------------------------------------------------------ ciclo

    /// <summary>Se mantiene por compatibilidad (GrenadeKit): el reloj lo mueve Process, que sí se llama siempre.</summary>
    public static void Update(double dt) { }

    /// <summary>Al abrir un mundo: sin efectos.</summary>
    public static void Clear()
    {
        Effects.Clear();
        _registered = null;
    }

    /// <summary>Avanza el reloj, expira los efectos y aplica el daño por segundo de las quemaduras y los venenos. Una vez por frame.</summary>
    public static void Process(float dt, EventHub hub, PlayerState? player)
    {
        _now += dt;
        if (!ReferenceEquals(_registered, hub)) { Register(hub); _registered = hub; }
        if (Effects.Count == 0) return;

        if (player != null && player.Hp <= 0f)   // al morir se pierden los efectos del jugador
            foreach (StatusKind k in Enum.GetValues<StatusKind>()) Effects.Remove((PlayerId, k));

        Scratch.Clear();
        Scratch.AddRange(Effects.Values);
        foreach (var f in Scratch)
        {
            var key = (f.Target?.Id ?? PlayerId, f.Kind);
            if (_now >= f.Until || (f.Target != null && !hub.Entities.Contains(f.Target))) { Effects.Remove(key); continue; }

            if (f.Target == null && !f.Notified)
            {
                f.Notified = true;
                string? message = f.Kind switch
                {
                    StatusKind.Burn => "Estas ardiendo",
                    StatusKind.Poison => "Estas envenenado",
                    StatusKind.Stun => "Estas aturdido",
                    StatusKind.Terror => "Un terror psionico te paraliza",
                    StatusKind.Shield => "Escudo activo",
                    _ => null,
                };
                if (message != null) hub.Notify(message);
            }

            if (f.Kind is not (StatusKind.Burn or StatusKind.Poison)) continue;
            f.Tick += dt;
            if (f.Tick < 1f) continue;
            f.Tick -= 1f;
            var ev = new GameEvent(f.Kind == StatusKind.Burn ? BurnDamage : PoisonDamage, f.Source, f.Amount);
            if (f.Target != null) hub.Send(f.Target, ev);
            else if (player != null && player.Hp > 0f) hub.Send(player, ev);
        }
    }

    // ------------------------------------------------------------------ manejadores de daño

    private static void Register(EventHub hub)
    {
        hub.On<Entity>(EntityTypes.Creature, BurnDamage, DotEntity);
        hub.On<Entity>(EntityTypes.Creature, PoisonDamage, DotEntity);
        hub.On<PlayerState>(EntityTypes.PlayerProto, BurnDamage, DotPlayer);
        hub.On<PlayerState>(EntityTypes.PlayerProto, PoisonDamage, DotPlayer);
    }

    /// <summary>Daño por segundo a una criatura: ignora la armadura. Si muere a manos del jugador, su botín pasa a él.</summary>
    private static void DotEntity(Entity e, GameEvent ev, EventHub hub)
    {
        float hp = e.GetFloat("hp") - ev.Amount;
        if (hp > 0f) { e.Set("hp", hp); return; }
        string loot = ev.Source is PlayerState killer ? Combat.Loot(e, killer) : "";
        hub.Notify($"{e.Label} muere ({ev.Kind.Name}){loot}");
        hub.Entities.Remove(e);
    }

    private static void DotPlayer(PlayerState p, GameEvent ev, EventHub hub)
    {
        if (p.GraceSeconds > 0f || p.Hp <= 0f) return;
        p.Hp = MathF.Max(0f, p.Hp - ev.Amount);   // ignora la armadura
        p.SecondsSinceHurt = 0f;
    }
}
