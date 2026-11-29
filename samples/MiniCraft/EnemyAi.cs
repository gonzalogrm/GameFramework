using GF.Core;
using GF.World;
using GF.World.Entities;
using GF.World.Events;
using GF.World.Map;
using GF.World.Voxel;
using Microsoft.Xna.Framework;

namespace MiniCraft;

/// <summary>
/// Cerebro de los enemigos (entidades con el componente "chase_player"). Máquina de estados:
///   Patrol   paseando (lo mueve NpcSystem). Si VE al jugador (alcance "aggro", niebla y línea de visión) se pone en Alerta; si lo tiene muy cerca, persigue ya.
///            Si OYE un ruido (AiNoise) va a investigarlo; si le hacen daño, se vuelve contra el jugador.
///   Alert    se queda quieto un instante (tiempo de reacción) y da un grito (ruido que oyen enemigos y criaturas cercanos).
///   Chase    persigue con A* (se replanifica cada ~1 s). Si pierde de vista al jugador 3 s, va a su última posición conocida.
///   Attack   a su alcance golpea cada "attack_cooldown" s (daño base + ataque de lo equipado).
///   Search   va al último sitio donde lo vio o al ruido, mira alrededor 4-7 s y vuelve a patrullar (30 s como máximo).
///   Retreat  moral: con menos del 25 % de vida, los que no son valientes huyen 8-12 s y no se retiran otra vez en 30 s.
/// Los depredadores de la fauna (PredatorAi) conservan la lógica anterior. Coordenadas LOCALES al jugador.
/// </summary>
internal sealed class EnemyAi
{
    private const int PathsPerFrame = 2;
    private const double MaxSpeed = 10.0;

    /// <summary>Multiplicador del alcance de visión entre dos puntos (ojos del enemigo, ojos del jugador). null = sin niebla. Lo asigna PlayScene (FogSystem.Sight).</summary>
    public static Func<Vec3d, Vec3d, float>? Visibility { get; set; }

    private readonly World<ushort> _world;
    private readonly BlockTable _table;
    private readonly WorldScale _scale;
    private readonly Random _rng = new(1234);
    private readonly List<Entity> _scratch = new();

    /// <summary>Menor = más jefe: los enemigos con la propiedad "leader" mandan sobre los demás; si no, el de id más bajo.</summary>
    private static long LeaderKey(Entity e) => e.HasProperty("leader") && e.GetBool("leader") ? e.Id - 1_000_000_000L : e.Id;

    /// <summary>Sistema de proyectiles al que disparan los enemigos a distancia (lo asigna NpcSystem).</summary>
    public ProjectileSystem? Projectiles { get; set; }
    private int _budget = PathsPerFrame;

    public EnemyAi(World<ushort> world, WorldScale scale)
    {
        _world = world; _scale = scale;
        _table = Blocks.Registry.GetTable();
    }

    public void BeginFrame() => _budget = PathsPerFrame;

    private float Rnd(float lo, float hi) => lo + _rng.NextSingle() * (hi - lo);

    private static void Go(AiMind m, NpcSystem.NpcState st, AiState state, float timer)
    {
        m.State = state;
        m.Timer = timer;
        m.StateTime = 0f;
        m.Arrived = false;
        m.HasGoal = false;
        m.AttackPhase = 0;
        st.Path = null;
    }

    private static void Init(Entity e, AiMind m)
    {
        m.Ready = true;
        m.State = AiState.Patrol;
        m.Courage = Hashing.Unit(Hashing.Mix(((ulong)e.Id * 0x9E3779B97F4A7C15UL) ^ 3UL));
        m.LastHp = -1f;
        m.NoiseSeq = AiNoise.Sequence;
    }

    /// <returns>true si el enemigo está comprometido (alerta, persiguiendo, atacando, buscando o retirándose): entonces manda wishX/wishZ, no el paseo.</returns>
    public bool Think(Entity e, NpcSystem.NpcState st, Vec3d local, Vec3d player, PlayerState target, EventHub hub, float dt,
        out float wishX, out float wishZ)
    {
        wishX = wishZ = 0f;
        if (e.Prototype is not { } proto || !proto.HasComponent("chase_player")) return false;
        st.AttackCooldown -= dt;
        if (PredatorAi.Applies(e)) return Legacy(e, st, local, player, target, hub, out wishX, out wishZ, dt);

        var m = st.Mind;
        if (!m.Ready) Init(e, m);
        if (m.GiveUp) { m.GiveUp = false; if (m.State == AiState.Search || m.State == AiState.Retreat) Go(m, st, AiState.Patrol, 0f); }   // atascado: abandona la búsqueda
        m.StateTime += dt;
        m.Timer -= dt;
        m.SocialCooldown -= dt;   // enfriamiento de la retirada
        if (m.AbilityCd != null) for (int i = 0; i < m.AbilityCd.Length; i++) m.AbilityCd[i] -= dt;
        m.LeapCd -= dt;
        if ((m.GroupTick -= dt) <= 0f) { m.GroupTick = 0.5f; ScanGroup(e, m, hub); }

        double dx = player.X - local.X, dz = player.Z - local.Z, dy = player.Y - local.Y;
        double dist = Math.Sqrt(dx * dx + dz * dz);
        bool alive = target.Hp > 0f;
        float hp = e.GetFloat("hp"), maxHp = MathF.Max(1f, e.GetFloat("max_hp"));
        bool hurt = m.LastHp >= 0f && hp < m.LastHp - 0.001f;
        m.LastHp = hp;
        if (hp < maxHp && !hurt && Mutations.Has(e, Mutation.Regen) && (m.RegenTimer += dt) >= 1f)   // mutación: se cura solo
        {
            m.RegenTimer = 0f;
            e.Set("hp", MathF.Min(maxHp, hp + 1f));
        }

        var atk = AttackCatalog.For(e);

        // Percepción: alcance (reducido por la niebla) y línea de visión (cada 0,2 s).
        double aggro = e.GetFloat("aggro");
        if (PlayerBody.IsCrouching) aggro *= 0.55;   // agachado se te ve desde mucho menos lejos
        if (dist <= aggro && dist > 1.2 && Visibility is { } sight)
            aggro *= sight(local + new Vec3d(0, 1.4, 0), player + new Vec3d(0, 1.4, 0));
        bool inRange = alive && dist <= aggro && Math.Abs(dy) <= 10.0;
        if ((m.Tick -= dt) <= 0f)
        {
            m.Tick = 0.2f;
            m.SeesPlayer = inRange && (dist < 3.0 || AiNoise.CanSee(_world, _table,
                local + new Vec3d(0, (e.Def?.Height ?? 1.8) * 0.9, 0), player + new Vec3d(0, 1.5, 0)));
        }
        if (!inRange) m.SeesPlayer = false;
        if (m.SeesPlayer) { m.HasLastSeen = true; m.LastSeenPos = player; m.SinceSeen = 0f; }
        else m.SinceSeen += dt;

        bool heard = Listen(e, m, local);

        if (!alive)
        {
            if (m.State != AiState.Patrol) Go(m, st, AiState.Patrol, 0f);
            return false;
        }

        // ---- Transiciones
        bool brave = m.Courage >= 0.7f || (e.HasProperty("leader") && e.GetBool("leader")) || m.LeaderNear || m.IsLeader;   // con un jefe cerca no se huye
        bool fighting = m.State == AiState.Chase || m.State == AiState.Attack || m.State == AiState.Ranged;
        if (fighting && !brave && hp / maxHp < 0.25f && m.SocialCooldown <= 0f)
            Go(m, st, AiState.Retreat, Rnd(8f, 12f));
        else if (hurt && m.State != AiState.Chase && m.State != AiState.Attack && m.State != AiState.Ranged && m.State != AiState.Retreat && m.State != AiState.Cast)
        {
            m.HasLastSeen = true; m.LastSeenPos = player; m.SinceSeen = 0f;   // le han hecho daño: se vuelve contra el jugador
            AiNoise.Emit(e.Position, 20f, e.Id, Factions.Of(e));   // pide ayuda a los de su facción
            Go(m, st, AiState.Chase, 0f);
        }
        else if (fighting && m.AttackPhase == 0 && TryStartCast(e, m, st, hub, dist, dy)) { }   // empieza a preparar una habilidad
        else switch (m.State)
        {
            case AiState.Alert:
                if (m.Timer <= 0f)
                {
                    if (m.SeesPlayer) Go(m, st, AiState.Chase, 0f);
                    else StartSearch(m, st, m.LastSeenPos);
                }
                break;

            case AiState.Chase:
            case AiState.Attack:
            case AiState.Ranged:
                if (m.SinceSeen > 3f) StartSearch(m, st, m.LastSeenPos);
                else if (atk.Kind == AttackKind.Ranged)
                {
                    // A distancia: se acerca hasta tenerte a tiro con línea de visión, y vuelve a perseguir si te pierde o te alejas.
                    if (m.State == AiState.Ranged) { if (m.AttackPhase == 0 && (m.SinceSeen > 1.5f || dist > atk.Range * 1.25)) Go(m, st, AiState.Chase, 0f); }
                    else if (m.SeesPlayer && dist <= atk.Range * 0.9 && Math.Abs(dy) < 12.0) Go(m, st, AiState.Ranged, 0f);
                }
                else if (dist <= atk.Range && Math.Abs(dy) < 1.8) { if (m.State != AiState.Attack) Go(m, st, AiState.Attack, 0f); }
                else if (m.State == AiState.Attack && m.AttackPhase == 0 && (dist > atk.Range + 0.6 || Math.Abs(dy) >= 2.5)) Go(m, st, AiState.Chase, 0f);
                break;

            case AiState.Cast:
                if (m.Timer <= 0f) { Execute(e, m, local, player, hub); Go(m, st, AiState.Chase, 0f); }
                break;

            case AiState.Search:
                if (m.SeesPlayer) Go(m, st, AiState.Chase, 0f);
                else if (heard) { m.Goal = m.HeardPos; m.HasGoal = true; m.Arrived = false; st.Path = null; }
                else if ((m.Arrived && m.Timer <= 0f) || m.StateTime > 30f) Go(m, st, AiState.Patrol, 0f);
                break;

            case AiState.Retreat:
                if (m.Timer <= 0f || dist > 28.0) { Go(m, st, AiState.Patrol, 0f); m.SocialCooldown = 30f; }
                break;

            default:   // Patrol
                if (m.State != AiState.Patrol) Go(m, st, AiState.Patrol, 0f);
                if (m.SeesPlayer)
                {
                    if (dist < 6.0) Go(m, st, AiState.Chase, 0f);
                    else { Go(m, st, AiState.Alert, 0.7f); AiNoise.Emit(e.Position, 16f, e.Id, Factions.Of(e)); }   // grito: lo atienden los de su facción
                }
                else if (heard) StartSearch(m, st, m.HeardPos);
                break;
        }

        // ---- Acciones
        if (m.LeapTime > 0f)   // en pleno salto: impulso hacia donde apuntaba al despegar
        {
            m.LeapTime -= dt;
            double leapSpeed = Math.Min(Math.Max(e.Speed * 2.5, 7.0), MaxSpeed);
            wishX = (float)(m.AimX * leapSpeed);
            wishZ = (float)(m.AimZ * leapSpeed);
            if (m.LeapTime <= 0f && dist <= 2.2 && Math.Abs(dy) < 2.0) Resolve(e, m, atk, local, player, target, hub);   // aterriza sobre el jugador
            return true;
        }
        switch (m.State)
        {
            case AiState.Cast:
            case AiState.Alert:
                return true;

            case AiState.Attack:
                if (m.AttackPhase == 1)   // preparando el golpe: quieto hasta que termine (comprometido)
                {
                    if ((m.WindTimer -= dt) <= 0f)
                    {
                        m.AttackPhase = 0;
                        st.AttackCooldown = e.GetFloat("attack_cooldown") * atk.CooldownMult;
                        Resolve(e, m, atk, local, player, target, hub);
                    }
                }
                else if (st.AttackCooldown <= 0f)
                {
                    if (atk.Windup > 0f)
                    {
                        double len = Math.Max(0.01, dist);
                        m.AimX = (float)(dx / len); m.AimZ = (float)(dz / len);   // hacia dónde mira el golpe
                        m.AttackPhase = 1;
                        m.WindTimer = atk.Windup;
                    }
                    else
                    {
                        st.AttackCooldown = e.GetFloat("attack_cooldown") * atk.CooldownMult;
                        Resolve(e, m, atk, local, player, target, hub);
                    }
                }
                return true;

            case AiState.Ranged:
            {
                if (m.AttackPhase == 1)   // preparando la descarga: quieto
                {
                    if ((m.WindTimer -= dt) <= 0f)
                    {
                        m.AttackPhase = 0;
                        st.AttackCooldown = e.GetFloat("attack_cooldown") * atk.CooldownMult;
                        m.StrikeAt = AiNoise.Now;   // retroceso al disparar
                        FireVolley(e, atk, local, player);
                    }
                    return true;
                }
                if (st.AttackCooldown <= 0f)
                {
                    double aimLen = Math.Max(0.01, dist);   // el láser apunta a donde estás ahora; el disparo sale hacia donde estés al terminar
                    m.AimX = (float)(dx / aimLen); m.AimZ = (float)(dz / aimLen); m.AimDist = (float)aimLen;
                    m.AttackPhase = 1;
                    m.WindTimer = MathF.Max(0.05f, atk.Windup);
                    return true;
                }

                double len = Math.Max(0.01, dist);
                if (dist < atk.KeepDistance)   // el jugador se acerca: retrocede
                {
                    double sp = Math.Min(e.Speed * 0.9 * StatusEffects.SpeedFactor(e), MaxSpeed);
                    if (Steering.Pick(_world, _table, local, -dx / len, -dz / len, out double bx, out double bz)) { wishX = (float)(bx * sp); wishZ = (float)(bz * sp); }
                }
                else   // se desplaza de lado para ser un blanco menos fácil
                {
                    double side = (((int)(m.StateTime / 2.5f) + (int)(e.Id & 1L)) & 1) == 0 ? 1.0 : -1.0;
                    double sp = Math.Min(e.Speed * 0.5 * StatusEffects.SpeedFactor(e), MaxSpeed);
                    if (Steering.Pick(_world, _table, local, -dz / len * side, dx / len * side, out double sx, out double sz)) { wishX = (float)(sx * sp); wishZ = (float)(sz * sp); }
                }
                return true;
            }

            case AiState.Chase:
                if (m.LeapCd <= 0f && m.SeesPlayer && st.OnGround && dist >= 3.0 && dist <= 8.0 && Math.Abs(dy) < 2.5 && Mutations.Has(e, Mutation.Leap))
                {
                    double len0 = Math.Max(0.01, dist);
                    m.AimX = (float)(dx / len0);
                    m.AimZ = (float)(dz / len0);
                    m.LeapTime = 0.6f;
                    m.LeapCd = Rnd(4f, 7f);
                    st.Vel.Y = 9f;   // despega
                    return true;
                }
                {
                    var chaseGoal = m.SeesPlayer ? player : m.LastSeenPos;
                    if (m.SeesPlayer && m.AllyCount >= 2 && m.Flank != 0 && dist > 5.0)
                    {
                        // En grupo, unos rodean por un lado y otros por el otro en vez de ir todos en fila.
                        double fl = Math.Max(0.01, dist);
                        chaseGoal = new Vec3d(player.X + (-dz / fl) * m.Flank * 4.0, player.Y, player.Z + (dx / fl) * m.Flank * 4.0);
                    }
                    Follow(e, st, local, chaseGoal, dt, 1.0, out wishX, out wishZ);
                    return true;
                }

            case AiState.Search:
            {
                if (!m.HasGoal) { Go(m, st, AiState.Patrol, 0f); return false; }
                double gx = m.Goal.X - local.X, gz = m.Goal.Z - local.Z;
                if (!m.Arrived && gx * gx + gz * gz < 4.0) { m.Arrived = true; m.Timer = Rnd(4f, 7f); }   // llega y mira alrededor
                if (!m.Arrived) Follow(e, st, local, m.Goal, dt, 0.8, out wishX, out wishZ);
                return true;
            }

            case AiState.Retreat:
            {
                double len = Math.Max(0.01, dist);
                double speed = Math.Min(e.Speed * 1.2 * StatusEffects.SpeedFactor(e), MaxSpeed);
                if (Steering.Pick(_world, _table, local, -dx / len, -dz / len, out double rx, out double rz)) { wishX = (float)(rx * speed); wishZ = (float)(rz * speed); }   // se retira por donde hay paso
                return true;
            }

            default:
                return false;
        }
    }

    /// <summary>Aplica el ataque: ¿está el jugador dentro de su forma ahora? Daño base + ataque equipado, por DamageMult.</summary>
    private static void Resolve(Entity e, AiMind m, AttackDef atk, Vec3d local, Vec3d player, PlayerState target, EventHub hub)
    {
        double dx = player.X - local.X, dz = player.Z - local.Z, dy = player.Y - local.Y;
        double dist = Math.Sqrt(dx * dx + dz * dz);
        m.StrikeAt = AiNoise.Now;   // animación: se estira al golpear
        if (atk.Kind == AttackKind.Area)
        {
            AiNoise.Emit(e.Position, 14f, e.Id);   // el impacto se oye
            VisualFx.Ring(local, new Color(200, 170, 120), atk.Radius, 24);   // onda de polvo
        }

        bool hit = atk.Kind switch
        {
            AttackKind.Cone => dist <= atk.Range + 0.3 && Math.Abs(dy) < 2.2 &&
                               (dist < 0.8 || (dx / dist * m.AimX + dz / dist * m.AimZ) >= Math.Cos(atk.Arc * 0.5 * Math.PI / 180.0)),
            AttackKind.Area => dist <= atk.Radius && Math.Abs(dy) < 0.9,   // saltando se esquiva
            _ => dist <= atk.Range + 0.4 && Math.Abs(dy) < 2.0,
        };
        if (!hit) return;

        hub.Send(target, new GameEvent(GameEvents.Melee, e, (e.GetFloat("damage") + Combat.Attack(e)) * atk.DamageMult));
        if (atk.Effect is { } fx) StatusEffects.ApplyPlayer(fx, atk.EffectAmount, atk.EffectSeconds, e);
        if (atk.Kind != AttackKind.Ranged && Mutations.Has(e, Mutation.Venom)) StatusEffects.ApplyPlayer(StatusKind.Poison, 0.6f, 5.0, e);   // mutación: golpes venenosos
        if (atk.Knockback > 0f && dist > 0.01)
            PlayerBody.PendingImpulse += new Vector3((float)(dx / dist) * atk.Knockback, 6f, (float)(dz / dist) * atk.Knockback);
    }

    /// <summary>Descarga de un ataque a distancia: Burst proyectiles con dispersión, apuntados al pecho del jugador (compensando la caída si el proyectil tiene gravedad).</summary>
    private void FireVolley(Entity e, AttackDef atk, Vec3d local, Vec3d player)
    {
        var ps = Projectiles;
        if (ps == null || atk.Shot == ProjectileType.None) return;
        var def = ProjectileDefs.Get(atk.Shot);
        var from = local + new Vec3d(0, (e.Def?.Height ?? 1.8) * 0.75, 0);
        var to = player + new Vec3d(0, 1.1, 0);
        double dx = to.X - from.X, dy = to.Y - from.Y, dz = to.Z - from.Z;
        double t = Math.Sqrt(dx * dx + dy * dy + dz * dz) / def.Speed;
        dy += 0.5 * def.Gravity * t * t;   // el proyectil cae mientras vuela: se apunta más alto
        var dir = new Vector3((float)dx, (float)dy, (float)dz);
        if (dir.LengthSquared() < 1e-6f) return;
        dir.Normalize();

        float damage = (e.GetFloat("damage") + Combat.Attack(e)) * atk.DamageMult;
        for (int i = 0; i < Math.Max(1, atk.Burst); i++)
            ps.Fire(from, dir + new Vector3(Rnd(-atk.Spread, atk.Spread), Rnd(-atk.Spread, atk.Spread), Rnd(-atk.Spread, atk.Spread)), atk.Shot, damage, e, atk.Effect, atk.EffectAmount, atk.EffectSeconds);
        AiNoise.Emit(e.Position, 16f, e.Id);   // el disparo se oye
    }

    /// <summary>Si alguna habilidad del tipo está lista y viene a cuento, empieza a prepararla (quieto, teñido de azul).</summary>
    private bool TryStartCast(Entity e, AiMind m, NpcSystem.NpcState st, EventHub hub, double dist, double dy)
    {
        var list = AbilityCatalog.For(e);
        if (list.Length == 0 || !m.SeesPlayer) return false;
        m.AbilityCd ??= new float[list.Length];
        for (int i = 0; i < list.Length; i++)
        {
            if (m.AbilityCd[i] > 0f) continue;
            var a = list[i];
            bool ok = a.Kind switch
            {
                AbilityKind.Shield => !StatusEffects.Has(e, StatusKind.Shield) && dist < 20.0,
                AbilityKind.Emp => dist <= a.Radius && Math.Abs(dy) < 3.0,
                AbilityKind.Summon => dist < 22.0 && CountOwned(e, a, hub) < a.Max,
                AbilityKind.Turret => dist > 7.0 && dist < 18.0 && CountOwned(e, a, hub) < a.Max,
                AbilityKind.Push => dist <= a.Radius && Math.Abs(dy) < 3.0,
                AbilityKind.Mind => dist <= a.Radius,
                AbilityKind.Heal => HurtAllyNear(e, a, hub),
                AbilityKind.Decoy => dist < 20.0 && CountOwned(e, a, hub) < a.Max,
                _ => false,
            };
            if (!ok) continue;
            m.AbilityCd[i] = a.Cooldown;
            Go(m, st, AiState.Cast, a.CastTime);
            m.CastingAbility = a;
            m.AttackPhase = 2;
            return true;
        }
        return false;
    }

    private bool HurtAllyNear(Entity e, AbilityDef a, EventHub hub)
    {
        _scratch.Clear();
        hub.Entities.QueryRadius(e.Position, a.Radius, _scratch);
        bool any = false;
        foreach (var t in _scratch)
            if (t.Prototype?.Is(EntityTypes.EnemyProto) == true && t.GetFloat("hp") < t.GetFloat("max_hp") * 0.6f) { any = true; break; }
        _scratch.Clear();
        return any;
    }

    private int CountOwned(Entity e, AbilityDef a, EventHub hub)
    {
        _scratch.Clear();
        hub.Entities.QueryRadius(e.Position, 40.0, _scratch);
        int n = 0;
        foreach (var t in _scratch) if (SummonRules.IsOwnedBy(t, a.Summon ?? "", e.Id)) n++;
        _scratch.Clear();
        return n;
    }

    /// <summary>Resuelve la habilidad preparada: escudo propio, pulso que aturde, drones o torreta.</summary>
    private void Execute(Entity e, AiMind m, Vec3d local, Vec3d player, EventHub hub)
    {
        var a = m.CastingAbility;
        m.CastingAbility = null;
        if (a == null) return;
        m.StrikeAt = AiNoise.Now;
        var fxColor = a.Kind switch
        {
            AbilityKind.Shield => new Color(90, 170, 255),
            AbilityKind.Emp => new Color(80, 255, 230),
            AbilityKind.Push => new Color(200, 120, 255),
            AbilityKind.Mind => new Color(190, 90, 255),
            AbilityKind.Heal => new Color(90, 255, 140),
            _ => new Color(120, 200, 255),
        };
        VisualFx.Burst(local + new Vec3d(0, 1.0, 0), fxColor, 16, 3.5f, 2.5f, 0.12f, 0.6f);
        if (a.Kind is AbilityKind.Emp or AbilityKind.Push) VisualFx.Ring(local, fxColor, a.Radius, 28);
        double dx = player.X - local.X, dz = player.Z - local.Z, dy = player.Y - local.Y;
        double dist = Math.Sqrt(dx * dx + dz * dz);

        switch (a.Kind)
        {
            case AbilityKind.Shield:
                StatusEffects.Apply(e, StatusKind.Shield, a.Amount, a.Seconds, e);
                break;

            case AbilityKind.Emp:
                AiNoise.Emit(e.Position, 18f, e.Id);
                if (dist <= a.Radius && Math.Abs(dy) < 3.0)
                {
                    StatusEffects.ApplyPlayer(StatusKind.Stun, 1f, a.Seconds, e);
                    StatusEffects.ApplyPlayer(StatusKind.Slow, 0.5f, a.Seconds + 2.0, e);
                }
                break;

            case AbilityKind.Push:   // empuje telequinético
                AiNoise.Emit(e.Position, 16f, e.Id);
                if (dist <= a.Radius && Math.Abs(dy) < 3.0 && dist > 0.01)
                    PlayerBody.PendingImpulse += new Vector3((float)(dx / dist) * a.Amount, 7f, (float)(dz / dist) * a.Amount);
                break;

            case AbilityKind.Mind:   // descarga mental: aturde un instante y deja aterrado
                if (dist <= a.Radius && m.SeesPlayer)
                {
                    StatusEffects.ApplyPlayer(StatusKind.Stun, 1f, a.Seconds, e);
                    StatusEffects.ApplyPlayer(StatusKind.Terror, 1f, a.Amount, e);
                }
                break;

            case AbilityKind.Heal:   // cura a los enemigos cercanos
                _scratch.Clear();
                hub.Entities.QueryRadius(e.Position, a.Radius, _scratch);
                foreach (var ally in _scratch)
                {
                    if (ally.Prototype?.Is(EntityTypes.EnemyProto) != true) continue;
                    float ahp = ally.GetFloat("hp"), amax = ally.GetFloat("max_hp");
                    if (ahp < amax) ally.Set("hp", MathF.Min(amax, ahp + a.Amount));
                }
                _scratch.Clear();
                break;

            case AbilityKind.Summon:
            case AbilityKind.Turret:
            case AbilityKind.Decoy:
            {
                if (a.Summon == null || !EntityTypes.Registry.TryGetId(a.Summon, out ushort id)) break;
                var def = EntityTypes.Registry.Get(id);
                string tag = SummonRules.TagFor(a.Summon, e.Id, hub.Entities.Time);
                int count = a.Kind == AbilityKind.Turret ? 1 : Math.Max(1, a.Max - CountOwned(e, a, hub));
                double len = Math.Max(0.01, dist);
                for (int i = 0; i < count; i++)
                {
                    double ang = _rng.NextDouble() * Math.PI * 2;
                    var pos = a.Kind == AbilityKind.Turret
                        ? new Vec3d(e.Position.X + dx / len * 1.5, e.Position.Y + 1.0, e.Position.Z + dz / len * 1.5)   // delante de él, hacia el jugador
                        : new Vec3d(e.Position.X + Math.Cos(ang) * 2.0, e.Position.Y + 1.5, e.Position.Z + Math.Sin(ang) * 2.0);
                    hub.Entities.Spawn(id, pos, def.DefaultSpeed, tag);
                }
                AiNoise.Emit(e.Position, 14f, e.Id);
                break;
            }
        }
    }

    /// <summary>Cada 0,5 s: cuántos aliados de su facción hay cerca, quién manda (jefe) y por qué flanco rodea al jugador.</summary>
    private void ScanGroup(Entity e, AiMind m, EventHub hub)
    {
        int faction = Factions.Of(e);
        m.Flank = (int)(e.Id % 3) - 1;
        if (faction == 0) { m.AllyCount = 0; m.IsLeader = m.LeaderNear = false; return; }

        _scratch.Clear();
        hub.Entities.QueryRadius(e.Position, 15.0, _scratch);
        int allies = 0;
        long mine = LeaderKey(e);
        bool higher = false;
        foreach (var t in _scratch)
        {
            if (ReferenceEquals(t, e) || t.Tier != SimulationTier.Active || t.Prototype?.Is(EntityTypes.EnemyProto) != true) continue;
            if (Factions.Of(t) != faction || t.GetFloat("hp") <= 0f) continue;
            allies++;
            if (LeaderKey(t) < mine) higher = true;
        }
        _scratch.Clear();
        m.AllyCount = allies;
        m.IsLeader = allies > 0 && !higher;
        m.LeaderNear = higher;
    }

    private static void StartSearch(AiMind m, NpcSystem.NpcState st, Vec3d goal)
    {
        Go(m, st, AiState.Search, 0f);
        m.Goal = goal;
        m.HasGoal = true;
    }

    /// <summary>Oído: el ruido más cercano emitido desde la última vez. Deja el punto en m.HeardPos (marco local).</summary>
    private bool Listen(Entity e, AiMind m, Vec3d local)
    {
        long seq = AiNoise.Sequence;
        bool any = false;
        double best = double.MaxValue;
        int myFaction = Factions.Of(e);
        for (long i = Math.Max(m.NoiseSeq, seq - AiNoise.Capacity); i < seq; i++)
        {
            if (!AiNoise.TryGet(i, out var n) || AiNoise.Now - n.Time > 2.0 || n.Source == e.Id) continue;
            if (n.Faction > 0 && n.Faction != myFaction) continue;   // un grito de otra facción no va con él
            double dx = _scale.DeltaX(e.Position.X, n.Pos.X), dz = n.Pos.Z - e.Position.Z;
            double d = Math.Sqrt(dx * dx + dz * dz);
            if (d > n.Radius || Math.Abs(n.Pos.Y - e.Position.Y) > 20.0 || d >= best) continue;
            best = d; any = true;
            m.HeardPos = new Vec3d(local.X + dx, n.Pos.Y, local.Z + dz);
        }
        m.NoiseSeq = seq;
        return any;
    }

    /// <summary>Camina hacia 'goal' siguiendo un camino A* (replanificado cada ~1 s y mientras quede presupuesto de búsquedas por frame).</summary>
    private void Follow(Entity e, NpcSystem.NpcState st, Vec3d local, Vec3d goal, float dt, double factor, out float wishX, out float wishZ)
    {
        wishX = wishZ = 0f;
        st.RepathTimer -= dt;
        if ((st.Path == null || st.RepathTimer <= 0f) && _budget > 0)
        {
            _budget--;
            st.RepathTimer = 0.8f + (float)_rng.NextDouble() * 0.4f;
            st.Path = VoxelPathfinder.FindPath(_world, Blocks.Registry, StandCell(local), StandCell(goal), maxNodes: 400);
            st.PathIndex = 0;
        }

        double tx = goal.X, tz = goal.Z;
        if (st.Path != null)
        {
            while (st.PathIndex < st.Path.Count)
            {
                var w = st.Path[st.PathIndex];
                double wx = w.X + 0.5 - local.X, wz = w.Z + 0.5 - local.Z;
                if (wx * wx + wz * wz < 0.2) { st.PathIndex++; continue; }
                tx = w.X + 0.5; tz = w.Z + 0.5;
                break;
            }
        }

        // Sin camino hasta la meta (el A* se acabó lejos de ella, o ni empezó) y con un obstáculo delante: espera a replanificar en vez de empujar contra la pared.
        bool exhausted = st.Path == null || st.PathIndex >= st.Path.Count;
        if (exhausted)
        {
            double gx = goal.X - local.X, gz = goal.Z - local.Z;
            if (gx * gx + gz * gz > 6.25 && !Steering.Open(_world, _table, local, gx, gz)) return;
        }

        double mx = tx - local.X, mz = tz - local.Z, len = Math.Sqrt(mx * mx + mz * mz);
        if (len > 1e-6)
        {
            double speed = Math.Min(e.Speed * factor * StatusEffects.SpeedFactor(e), MaxSpeed);
            wishX = (float)(mx / len * speed);
            wishZ = (float)(mz / len * speed);
        }
    }

    /// <summary>La lógica anterior (sin estados), que siguen usando los depredadores de la fauna.</summary>
    private bool Legacy(Entity e, NpcSystem.NpcState st, Vec3d local, Vec3d player, PlayerState target, EventHub hub,
        out float wishX, out float wishZ, float dt)
    {
        wishX = wishZ = 0f;
        double dx = player.X - local.X, dz = player.Z - local.Z, dy = player.Y - local.Y;
        double dist = Math.Sqrt(dx * dx + dz * dz);

        double aggro = e.GetFloat("aggro");
        if (dist <= aggro && dist > 1.2 && Visibility is { } sight)
            aggro *= sight(local + new Vec3d(0, 1.4, 0), player + new Vec3d(0, 1.4, 0));

        if (target.Hp <= 0f || dist > aggro || Math.Abs(dy) > 10)
        {
            st.Path = null;
            return false;
        }

        if (dist <= 1.2 && Math.Abs(dy) < 1.8)
        {
            if (st.AttackCooldown <= 0f)
            {
                st.AttackCooldown = e.GetFloat("attack_cooldown");
                hub.Send(target, new GameEvent(GameEvents.Melee, e, e.GetFloat("damage") + Combat.Attack(e)));
            }
            return true;
        }

        Follow(e, st, local, player, dt, 1.0, out wishX, out wishZ);
        return true;
    }

    private static CellCoord StandCell(Vec3d p) =>
        new(IntMath.FloorToInt(p.X), IntMath.FloorToInt(p.Y + 0.1), IntMath.FloorToInt(p.Z));
}
