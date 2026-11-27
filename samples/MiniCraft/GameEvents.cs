using GF.World.Entities;
using GF.World.Events;
using GF.World.Voxel;

namespace MiniCraft;

/// <summary>
/// Los tipos de evento del juego y la tabla de quién procesa cuáles. Todo se declara por PROTOTIPO: los aldeanos aceptan la
/// conversación, las criaturas aceptan el daño, el tronco y las hojas aceptan el fuego... El resto de receptores (un árbol, una
/// piedra) puede recibir el mismo evento, pero no está en su lista de aceptados y no hace nada.
/// </summary>
public static class GameEvents
{
    // Jerarquía de eventos: quien acepta "dano" procesa también "golpe", "fuego" y "bola_de_fuego".
    public static readonly EventKind Conversation = new("conversacion");
    public static readonly EventKind Damage = new("dano");
    public static readonly EventKind Melee = Damage.Derive("golpe");
    public static readonly EventKind Fire = Damage.Derive("fuego");
    public static readonly EventKind Fireball = Fire.Derive("bola_de_fuego");
    public static readonly EventKind Alarm = new("alarma");
    /// <summary>Daño devuelto por el componente "thorns" (hereda de daño, pero no vuelve a activar espinas).</summary>
    public static readonly EventKind Thorns = Damage.Derive("espinas");

    // Los emite LightWatcher al medir la luz de las entidades: el nivel (0..15) viaja en Amount.
    public static readonly EventKind DarkEnter = new("entra_oscuridad");
    public static readonly EventKind LightEnter = new("entra_luz");

    public static void Register(EventHub hub)
    {
        // ---- Entidades ----
        // Toda criatura (aldeano, perro, caravana...) sufre daño de cualquier tipo y oye las alarmas. Se hereda por prototipo.
        hub.On<Entity>(EntityTypes.Creature, Damage, TakeDamage);
        // El jugador también procesa el daño (de los enemigos).
        hub.On<PlayerState>(EntityTypes.PlayerProto, Damage, PlayerTakesDamage);
        hub.On<Entity>(EntityTypes.Creature, Alarm, HearAlarm);
        // La luz tiene consecuencias: en la oscuridad las criaturas se asustan; al volver a la luz se calman.
        hub.On<Entity>(EntityTypes.Creature, DarkEnter, GetsScared);
        hub.On<Entity>(EntityTypes.Creature, LightEnter, CalmsDown);
        // La conversación solo la procesan quienes tienen manejador: los aldeanos y los perros (cada uno a su manera).
        // Las caravanas, por ejemplo, la reciben y la ignoran.
        hub.On<Entity>(EntityTypes.VillagerProto, Conversation, VillagerTalks);
        hub.On<Entity>(EntityTypes.DogProto, Conversation, DogBarks);

        // ---- Bloques ----
        // El tronco y las hojas arden. Piedra, tierra, arena... reciben el fuego y lo ignoran; ninguno procesa la conversación.
        hub.On<BlockRef>(Blocks.Registry.Get(Blocks.Log).Props!, Fire, BlockBurns);
        hub.On<BlockRef>(Blocks.Registry.Get(Blocks.Leaves).Props!, Fire, BlockBurns);
    }

    // ------------------------------------------------------------------ manejadores de entidades

    private static void TakeDamage(Entity e, GameEvent ev, EventHub hub)
    {
        // Los componentes de lo que lleva equipado reciben el evento (espinas...). Después, el escudo absorbe y la armadura que lleve puesta resta daño (mínimo 0,5).
        ItemBehaviors.OnHolderEvent(e, ev, hub);
        if (e.Data is NpcSystem.NpcState hit) hit.Mind.HurtAt = AiNoise.Now;   // flash al ser herido
        float incoming = StatusEffects.Absorb(e, ev.Amount);
        if (incoming <= 0f) return;   // el escudo lo absorbió entero
        // Mutaciones: espinas (devuelve daño a quien lo golpea) y sangre ácida (quema al jugador que lo golpea cuerpo a cuerpo).
        if (Mutations.Has(e, Mutation.Thorns) && ev.Source is IEventReceiver attacker && !ev.Kind.Is(Thorns))
            hub.Send(attacker, new GameEvent(Thorns, e, 1.5f));
        if (Mutations.Has(e, Mutation.Acid) && ev.Source is PlayerState && ev.Kind.Is(Melee))
            StatusEffects.ApplyPlayer(StatusKind.Burn, 0.8f, 3.0, e);
        float amount = MathF.Max(0.5f, incoming - Combat.Defense(e));
        float hp = e.GetFloat("hp") - amount;
        if (hp > 0f)
        {
            e.Set("hp", hp);                                    // solo esta instancia guarda su vida nueva
            hub.Emit(e, new GameEvent(Alarm), 15);              // grita: las criaturas cercanas lo oyen
            return;
        }
        // Si lo mata el jugador, todo lo que llevaba (inventario y equipo) pasa a su inventario.
        string loot = ev.Source is PlayerState killer ? Combat.Loot(e, killer) : "";
        string verb = e.Prototype?.HasComponent("container") == true ? "se abre" : $"muere ({ev.Kind.Name})";   // un alijo es un contenedor
        hub.Notify($"{e.Label} {verb}{loot}");
        hub.Entities.Remove(e);
    }

    /// <summary>El jugador recibe daño (de los enemigos): el escudo lo absorbe y la armadura que lleva puesta lo reduce. Tras reaparecer es invulnerable unos segundos.</summary>
    private static void PlayerTakesDamage(PlayerState player, GameEvent ev, EventHub hub)
    {
        if (player.GraceSeconds > 0f || player.Hp <= 0f) return;
        ItemBehaviors.OnHolderEvent(player, ev, hub);
        float incoming = StatusEffects.Absorb(null, ev.Amount);
        if (incoming <= 0f) { hub.Notify("Tu escudo absorbe el golpe"); return; }
        float amount = MathF.Max(0.5f, incoming - Combat.Defense(player));
        player.Hp = MathF.Max(0f, player.Hp - amount);
        player.SecondsSinceHurt = 0f;
        hub.Notify($"{(ev.Source as IEventReceiver)?.Label ?? "Algo"} te golpea: -{amount:0.#} HP");
    }

    private static void HearAlarm(Entity e, GameEvent ev, EventHub hub) =>
        e.Set("fear", e.GetFloat("fear") + 1f);

    private static void GetsScared(Entity e, GameEvent ev, EventHub hub)
    {
        e.Set("fear", e.GetFloat("fear") + 1f);   // (sin mensaje: de noche lo dispararían todos los enemigos a la vez)
    }

    private static void CalmsDown(Entity e, GameEvent ev, EventHub hub) =>
        e.Set("fear", MathF.Max(0f, e.GetFloat("fear") - 1f));

    private static void VillagerTalks(Entity e, GameEvent ev, EventHub hub)
    {
        string line =
            e.GetFloat("fear") >= 3f ? "Alejate, tengo miedo!" :
            e.GetFloat("hp") < e.GetFloat("max_hp") ? "Ay... estoy herido" :
            "Buenos dias, forastero!";
        hub.Notify($"{e.Label}: {line}");
    }

    /// <summary>Hablar con un perro lo convierte en compañero (te sigue y ataca a los enemigos cercanos); hablarle otra vez lo deja donde está.</summary>
    private static void DogBarks(Entity e, GameEvent ev, EventHub hub)
    {
        bool ally = e.Tag == AllyAi.Tag;
        e.Tag = ally ? null : AllyAi.Tag;
        hub.Notify(ally ? $"{e.Label}: Guau. Se queda aqui" : $"{e.Label}: Guau guau! Te seguira y te defendera");
    }

    // ------------------------------------------------------------------ manejadores de bloques

    private static void BlockBurns(BlockRef block, GameEvent ev, EventHub hub)
    {
        if (block.TryGetFloat("durability", out float durability) && durability - ev.Amount > 0f)
            block.Set("durability", durability - ev.Amount);    // chamuscado: solo este bloque guarda el cambio
        else
            block.Destroy();
    }
}
