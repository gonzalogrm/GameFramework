using GF.Core;
using GF.World;
using GF.World.Entities;
using GF.World.Map;
using GF.World.Voxel;

namespace MiniCraft;

/// <summary>Memoria y estado de la IA de UNA entidad activa (vive en NpcState; se descarta al desactivarse).</summary>
internal sealed class AiMind
{
    public AiState State = AiState.Idle;
    public float StateTime, Timer;
    public bool Arrived, Ready, HasGoal;
    public Vec3d Goal;
    public long TargetId = -1;

    // Personalidad (0..1), fija por entidad (sale de su id).
    public float Curiosity, Sociability, Courage, Laziness;

    // Necesidades y enfriamientos.
    public float Boredom, CuriosityCooldown, SocialCooldown, SafeTime, HopTimer, FearTick, Tick;

    // Percepción (se refresca cada ~0.3 s; posiciones en el marco local del jugador).
    public bool Threat;
    public Vec3d ThreatPos;
    public float PlayerDist;
    public bool PlayerNear;
    public Entity? Friend;
    public AiMind? FriendMind;
    public float FriendDist;
    public bool PartnerFound, PartnerSocial;
    public Vec3d PartnerPos;
    public float PartnerDist;

    // Memoria: dónde y cuándo vio por última vez una amenaza, y el último ruido que oyó.
    public bool HasLastSeen;
    public Vec3d LastSeenPos;
    public float SinceSeen = 999f;
    public bool HeardNew;
    public Vec3d HeardPos;
    public float HeardDist;
    public long NoiseSeq;

    // Hogar y ritmo: dónde vive (donde apareció), y si es de los que trasnochan.
    public bool HasHome, NightOwl;
    public Vec3d Home;

    // Manada: cuántos de su tipo hay cerca, hacia dónde queda su centro y si alguno de ellos huye (alarma).
    public int HerdCount;
    public float HerdDx, HerdDz, HerdDist;
    public bool Alarm;
    public Vec3d AlarmPos;

    // Presa o rival que persigue un depredador (PredatorAi).
    public Entity? TargetEntity;

    // Enemigos (EnemyAi): si ve al jugador ahora y la vida del último frame (para notar que le han hecho daño).
    public bool SeesPlayer;
    public float LastHp = -1f;

    // Ataque en curso (AttackDef): 0 listo, 1 preparando el golpe (WindTimer) con la dirección fijada (AimX, AimZ).
    public int AttackPhase;   // 2 = preparando una habilidad (AbilityDef)
    public float WindTimer, AimX, AimZ;

    // Habilidad en preparación y enfriamientos de las del tipo (AbilityCatalog).
    public AbilityDef? CastingAbility;
    public float[]? AbilityCd;

    // Mutaciones: regeneración (RegenTimer) y salto (LeapTime en el aire, LeapCd de enfriamiento).
    public float RegenTimer, LeapTime, LeapCd;

    // Grupo (EnemyAi): aliados de su facción cerca, si es el jefe o hay uno cerca y por qué flanco rodea (-1, 0, 1).
    public float GroupTick;
    public int AllyCount, Flank;
    public bool IsLeader, LeaderNear;

    // Atasco (NpcSystem): tras varios intentos seguidos sin avanzar, la IA abandona su objetivo actual.
    public bool GiveUp;
    public int StuckCount;

    // Animación y aviso visual: cuándo golpeó/disparó y cuándo lo hirieron por última vez (AiNoise.Now), y a qué distancia apunta su disparo.
    public double StrikeAt, HurtAt;
    public float AimDist;
}

/// <summary>
/// Cerebro de las criaturas pacíficas (aldeanos, perros, fauna herbívora...): una máquina de estados con personalidad.
/// Calma: parado, paseando, descansando, pastando, aburrido (da saltitos), curioso (se acerca al jugador y lo mira), conversando (dos entidades iguales se juntan).
/// Miedo: alerta, huyendo (de enemigos y, la fauna salvaje, del jugador) y con miedo (agazapado mientras "fear" baja).
/// Mientras gobierna, NpcSystem no usa el destino del almacén. Los enemigos y los guardas se tratan en otros parches.
/// </summary>
internal sealed class AiBrain
{
    private const double MaxSpeed = 10.0;
    private const float PerceiveEvery = 0.3f;

    private readonly EntityStore _store;
    private readonly World<ushort> _world;
    private readonly BlockTable _table;
    private readonly WorldScale _scale;
    private readonly Func<Vec3d, Vec3d> _wanderFrom;
    private readonly Random _rng = new(9157);
    private readonly List<Entity> _scratch = new();

    public AiBrain(EntityStore store, World<ushort> world, WorldScale scale, Func<Vec3d, Vec3d> wanderFrom)
    {
        _store = store; _world = world; _scale = scale; _wanderFrom = wanderFrom;
        _table = Blocks.Registry.GetTable();
    }

    public static bool Applies(Entity e) =>
        e.Speed > 0.1 && e.TypeId != EntityTypes.Caravan && e.Prototype is { } p && p.Is(EntityTypes.Creature) &&
        !p.Is(EntityTypes.EnemyProto) && !p.HasComponent("container") && !GuardAi.IsGuard(e) && e.Tag != AllyAi.Tag;

    private static bool IsWild(Entity e) => e.Def != null && e.Def.Name.StartsWith("fauna_", StringComparison.Ordinal);

    private static float Trait(Entity e, ulong salt) =>
        Hashing.Unit(Hashing.Mix(((ulong)e.Id * 0x9E3779B97F4A7C15UL) ^ salt));

    private float Rnd(float lo, float hi) => lo + _rng.NextSingle() * (hi - lo);

    // ------------------------------------------------------------------ ciclo

    /// <returns>true si la IA gobierna al entero este frame (wishX/wishZ, aunque sean 0).</returns>
    public bool Think(Entity e, NpcSystem.NpcState st, Vec3d local, Vec3d player, float dt, out float wishX, out float wishZ)
    {
        wishX = wishZ = 0f;
        if (!Applies(e)) return false;
        var m = st.Mind;
        if (!m.Ready) Init(e, m);
        if (m.GiveUp)   // atascado varias veces: deja de intentar llegar a donde iba
        {
            m.GiveUp = false;
            if (m.State is AiState.Wander or AiState.Bored or AiState.Curious or AiState.Social or AiState.Return or AiState.Search) Enter(m, AiState.Idle, Rnd(2f, 5f));
        }

        m.StateTime += dt;
        m.CuriosityCooldown -= dt;
        m.SocialCooldown -= dt;
        m.HopTimer -= dt;
        m.SinceSeen += dt;

        double pdx = player.X - local.X, pdz = player.Z - local.Z;
        m.PlayerDist = (float)Math.Sqrt(pdx * pdx + pdz * pdz);
        m.PlayerNear = Math.Abs(player.Y - local.Y) < 6.0;

        if ((m.Tick -= dt) <= 0f) { m.Tick = PerceiveEvery; Perceive(e, m, local, player); }

        if ((m.FearTick += dt) >= 1f)   // el miedo se va calmando solo
        {
            m.FearTick = 0f;
            float f = e.GetFloat("fear");
            if (f > 0f && m.State != AiState.Flee) e.Set("fear", MathF.Max(0f, f - 0.25f));
        }

        Decide(e, m, dt);
        Act(e, m, st, local, player, out wishX, out wishZ);
        return true;
    }

    private void Init(Entity e, AiMind m)
    {
        m.Ready = true;
        bool wild = IsWild(e);
        m.Curiosity = Trait(e, 1) * (wild ? 0.3f : 1f);
        m.Sociability = Trait(e, 2);
        m.Courage = Trait(e, 3) * (wild ? 0.4f : 1f);
        m.Laziness = Trait(e, 4);
        m.NoiseSeq = AiNoise.Sequence;
        m.Home = e.Position; m.HasHome = true;
        m.NightOwl = Trait(e, 5) < (wild ? 0.3f : 0.12f);
		VillagerLife.ApplyIdentity(e, m);
		m.Tick = _rng.NextSingle() * PerceiveEvery;
        Enter(m, AiState.Idle, Rnd(0f, 3f));
    }

    private static void Enter(AiMind m, AiState state, float timer)
    {
        m.State = state;
        m.Timer = timer;
        m.StateTime = 0f;
        m.Arrived = false;
        m.HasGoal = false;
        m.TargetId = -1;
    }

    // ------------------------------------------------------------------ percepción

    private void Perceive(Entity e, AiMind m, Vec3d local, Vec3d player)
    {
        _scratch.Clear();
        _store.QueryRadius(e.Position, 16.0, _scratch);

        m.Threat = false;
        m.Friend = null; m.FriendMind = null;
        m.PartnerFound = false; m.PartnerSocial = false;
        m.Alarm = false;
        double herdX = 0, herdZ = 0;
        int herdN = 0;
        double fearRange = IsWild(e) ? 9.0 : 10.0, bestThreat = double.MaxValue, bestFriend = double.MaxValue;

        foreach (var t in _scratch)
        {
            if (ReferenceEquals(t, e) || t.Tier != SimulationTier.Active) continue;
            double dx = _scale.DeltaX(e.Position.X, t.Position.X), dz = t.Position.Z - e.Position.Z, dy = t.Position.Y - e.Position.Y;
            double d = Math.Sqrt(dx * dx + dz * dz);
            var pos = new Vec3d(local.X + dx, t.Position.Y, local.Z + dz);

            if (t.Prototype?.Is(EntityTypes.EnemyProto) == true)
            {
                // Solo la ve si no hay bloques opacos por medio (o si está pegada a ella).
                if (d < fearRange && Math.Abs(dy) < 8.0 && d < bestThreat && (d < 3.5 || Sees(e, local, pos, t.Def?.Height ?? 1.8)))
                {
                    bestThreat = d; m.Threat = true; m.ThreatPos = pos;
                    m.HasLastSeen = true; m.LastSeenPos = pos; m.SinceSeen = 0f;
                }
                continue;
            }

            var tm = (t.Data as NpcSystem.NpcState)?.Mind;
            if (t.TypeId == e.TypeId)
            {
                herdX += pos.X; herdZ += pos.Z; herdN++;
                if (tm != null && tm.State == AiState.Flee && d < 14.0) { m.Alarm = true; m.AlarmPos = tm.ThreatPos; }   // los demás huyen: contagio
            }
            if (m.State == AiState.Social && t.Id == m.TargetId)
            {
                m.PartnerFound = true;
                m.PartnerPos = pos;
                m.PartnerDist = (float)d;
                m.PartnerSocial = tm != null && tm.State == AiState.Social && tm.TargetId == e.Id;
            }

            if (t.TypeId == e.TypeId && d > 3.0 && d < 12.0 && d < bestFriend && tm != null && tm.Ready &&
                (tm.State == AiState.Idle || tm.State == AiState.Wander || tm.State == AiState.Rest || tm.State == AiState.Graze))
            {
                bestFriend = d; m.Friend = t; m.FriendMind = tm; m.FriendDist = (float)d;
            }
        }
        _scratch.Clear();
        m.HerdCount = herdN;
        if (herdN > 0)
        {
            m.HerdDx = (float)(herdX / herdN - local.X);
            m.HerdDz = (float)(herdZ / herdN - local.Z);
            m.HerdDist = MathF.Sqrt(m.HerdDx * m.HerdDx + m.HerdDz * m.HerdDz);
        }

        // La fauna salvaje desconfía del jugador: huye si se acerca demasiado.
        if (!m.Threat && IsWild(e) && m.PlayerNear && m.PlayerDist < 6f * (1.1f - 0.4f * m.Courage) * (PlayerBody.IsCrouching ? 0.5f : 1f) &&
            (m.PlayerDist < 3.5f || Sees(e, local, player, 1.8)))
        {
            m.Threat = true;
            m.ThreatPos = player;
            m.HasLastSeen = true; m.LastSeenPos = player; m.SinceSeen = 0f;
        }

        // Oído: el ruido más cercano de los emitidos desde la última percepción.
        long seq = AiNoise.Sequence;
        for (long n0 = Math.Max(m.NoiseSeq, seq - AiNoise.Capacity); n0 < seq; n0++)
        {
            if (!AiNoise.TryGet(n0, out var n) || AiNoise.Now - n.Time > 2.0 || n.Source == e.Id || n.Faction < 0) continue;   // los pasos del jugador solo los oyen los enemigos
            double dx = _scale.DeltaX(e.Position.X, n.Pos.X), dz = n.Pos.Z - e.Position.Z, dy = n.Pos.Y - e.Position.Y;
            double d = Math.Sqrt(dx * dx + dz * dz);
            if (d > n.Radius * (IsWild(e) ? 1.3 : 1.0) || Math.Abs(dy) > 20.0) continue;
            if (m.HeardNew && d >= m.HeardDist) continue;
            m.HeardNew = true; m.HeardDist = (float)d;
            m.HeardPos = new Vec3d(local.X + dx, n.Pos.Y, local.Z + dz);
        }
        m.NoiseSeq = seq;
    }

    /// <summary>Línea de visión entre los ojos de 'e' y un punto (marco local del jugador).</summary>
    private bool Sees(Entity e, Vec3d fromLocal, Vec3d toLocal, double toHeight) =>
        AiNoise.CanSee(_world, _table, fromLocal + new Vec3d(0, (e.Def?.Height ?? 1.0) * 0.9, 0), toLocal + new Vec3d(0, toHeight * 0.9, 0));

    // ------------------------------------------------------------------ decisiones

    private void Decide(Entity e, AiMind m, float dt)
    {
        float fear = e.GetFloat("fear");
        m.Timer -= dt;

        if (m.Threat)
        {
            m.SafeTime = 0f;
            if (m.State != AiState.Flee) Enter(m, AiState.Flee, 0f);
            return;
        }
        m.SafeTime += dt;

        switch (m.State)
        {
            case AiState.Flee:
                if (m.SafeTime > 2.5f) { if (fear >= 3f) Enter(m, AiState.Fear, 6f); else Enter(m, AiState.Alert, 1.5f); }
                return;
            case AiState.Fear:
                if (fear < 1.5f || m.StateTime > 20f) Enter(m, AiState.Idle, 2f);
                return;
            case AiState.Alert:
                if (m.Timer <= 0f) Enter(m, AiState.Idle, 1f);
                return;
        }

        if (fear >= 3f) { Enter(m, AiState.Fear, 6f); return; }

        if (m.HeardNew && m.State == AiState.Sleep)
        {
            m.HeardNew = false;
            if (m.HeardDist < 10f) { Enter(m, AiState.Alert, 3f); return; }   // un ruido cercano despierta
        }
        if (m.Alarm)
        {
            m.Alarm = false;
            if (m.Courage < 0.7f && m.State is AiState.Idle or AiState.Wander or AiState.Rest or AiState.Graze or AiState.Bored or AiState.Curious or AiState.Social or AiState.Sleep)
            {
                Enter(m, AiState.Flee, 0f);
                m.ThreatPos = m.AlarmPos;
                m.SafeTime = 1.0f;   // huye con los demás un par de segundos
                return;
            }
        }
        if (m.HeardNew)
        {
            m.HeardNew = false;
            if (m.State is AiState.Idle or AiState.Wander or AiState.Rest or AiState.Graze or AiState.Bored or AiState.Curious or AiState.Social)
            {
                ReactToNoise(e, m);
                return;
            }
        }

        switch (m.State)
        {
            case AiState.Idle:
                if (AiClock.IsNight && !m.NightOwl) { GoToBed(e, m); return; }
                m.Boredom += dt / (45f + 45f * m.Laziness);
                if (m.Boredom >= 1f) { Enter(m, AiState.Bored, Rnd(6f, 12f)); return; }
                if (m.PlayerNear && m.PlayerDist < 14f && m.PlayerDist > 4f && m.CuriosityCooldown <= 0f && _rng.NextSingle() < m.Curiosity * 0.1f * dt)
                {
                    Enter(m, AiState.Curious, 0f);
                    return;
                }
                if (m.Friend != null && m.FriendMind != null && m.SocialCooldown <= 0f && _rng.NextSingle() < m.Sociability * 0.15f * dt)
                {
                    StartSocial(e, m);
                    return;
                }
                if (m.Timer <= 0f) PickNext(e, m);
                break;

            case AiState.Rest:
            case AiState.Graze:
                if (m.Timer <= 0f) Enter(m, AiState.Idle, Rnd(1f, 3f));
                break;

            case AiState.Bored:
                if (m.Timer <= 0f) { m.Boredom = 0f; Enter(m, AiState.Idle, Rnd(1f, 3f)); }
                break;

            case AiState.Curious:
                if (m.PlayerDist > 22f || m.StateTime > 25f) { m.CuriosityCooldown = Rnd(25f, 45f); Enter(m, AiState.Idle, 1f); break; }
                if (!m.Arrived && m.PlayerDist <= 3.5f) { m.Arrived = true; m.Timer = Rnd(3f, 7f); }
                else if (m.Arrived && m.Timer <= 0f) { m.CuriosityCooldown = Rnd(30f, 60f); Enter(m, AiState.Idle, 1f); }
                break;

            case AiState.Social:
                if ((m.StateTime > 1.2f && (!m.PartnerFound || !m.PartnerSocial)) || m.StateTime > 40f) { EndSocial(m); break; }
                if (!m.Arrived && m.PartnerFound && m.PartnerDist <= 2.4f) { m.Arrived = true; m.Timer = Rnd(4f, 9f); }
                else if (m.Arrived && m.Timer <= 0f) EndSocial(m);
                break;

            case AiState.Wander:
                if (m.Timer <= 0f) Enter(m, AiState.Idle, Rnd(2f, 6f));
                break;

            case AiState.Sleep:
                if (!AiClock.IsNight && m.StateTime > 5f) Enter(m, AiState.Idle, Rnd(0f, 15f));   // se despiertan escalonados
                break;

            case AiState.Return:
                if (m.StateTime > 60f) Enter(m, AiClock.IsNight && !m.NightOwl ? AiState.Sleep : AiState.Idle, 1f);
                break;

            case AiState.Search:
                if (m.StateTime > 25f || (m.Arrived && m.Timer <= 0f)) Enter(m, AiState.Idle, 2f);
                break;

            default:   // estados aún sin comportamiento: vuelve a la calma
                Enter(m, AiState.Idle, 1f);
                break;
        }
    }

    /// <summary>Un ruido: los asustadizos huyen de él, los valientes y curiosos van a mirar (Search) y el resto se pone alerta.</summary>
    private void ReactToNoise(Entity e, AiMind m)
    {
        if (IsWild(e) || m.Courage < 0.35f)
        {
            Enter(m, AiState.Flee, 0f);
            m.ThreatPos = m.HeardPos;
            m.SafeTime = 1.2f;   // huye un par de segundos y se calma
        }
        else if (m.Courage > 0.5f && m.Curiosity > 0.4f)
        {
            Enter(m, AiState.Search, 0f);
            m.Goal = m.HeardPos;
            m.HasGoal = true;
        }
        else Enter(m, AiState.Alert, Rnd(1.5f, 3f));
    }

    private double HomeDist(Entity e, AiMind m)
    {
        double dx = _scale.DeltaX(e.Position.X, m.Home.X), dz = m.Home.Z - e.Position.Z;
        return Math.Sqrt(dx * dx + dz * dz);
    }

    private double Tether(Entity e) => IsWild(e) ? 120.0 : 45.0;

    /// <summary>De noche: los domésticos vuelven a casa y duermen; la fauna salvaje duerme donde está.</summary>
    private void GoToBed(Entity e, AiMind m)
    {
        if (!IsWild(e) && m.HasHome && HomeDist(e, m) > 6.0) Enter(m, AiState.Return, 0f);
        else Enter(m, AiState.Sleep, 0f);
    }

    private void PickNext(Entity e, AiMind m)
    {
		if (!IsWild(e) && VillagerLife.WorkGoal(e, _rng) is { } workGoal) { StartGoto(e, m, workGoal); return; }
		if (!IsWild(e) && m.HasHome && HomeDist(e, m) > Tether(e) * 1.3) { Enter(m, AiState.Return, 0f); return; }
        float r = _rng.NextSingle();
        if (IsWild(e))
        {
            if (r < 0.4f) Enter(m, AiState.Graze, Rnd(4f, 9f)); else StartWander(e, m);
            return;
        }
        if (r < 0.12f + 0.35f * m.Laziness) Enter(m, AiState.Rest, Rnd(5f, 12f)); else StartWander(e, m);
    }

	private void StartGoto(Entity e, AiMind m, Vec3d goal)
	{
		Enter(m, AiState.Wander, Rnd(15f, 30f));
		m.Goal = goal;
		m.HasGoal = true;
		_store.SetDestination(e, goal);
	}


	private void StartWander(Entity e, AiMind m)
    {
        var goal = _wanderFrom(e.Position);
        if (m.HasHome)   // atado a su zona: si el destino queda lejos de casa, se elige uno cerca
        {
            double hx = _scale.DeltaX(m.Home.X, goal.X), hz = goal.Z - m.Home.Z;
            if (Math.Sqrt(hx * hx + hz * hz) > Tether(e))
            {
                double ang = _rng.NextDouble() * Math.PI * 2, r = 3 + _rng.NextDouble() * 15;
                goal = new Vec3d(m.Home.X + Math.Cos(ang) * r, m.Home.Y, m.Home.Z + Math.Sin(ang) * r);
            }
        }
        if (IsWild(e) && m.HerdCount > 0 && m.HerdDist > 5f)   // la manada se mantiene unida
        {
            double ang = _rng.NextDouble() * Math.PI * 2, r = 2 + _rng.NextDouble() * 4;
            goal = new Vec3d(e.Position.X + m.HerdDx + Math.Cos(ang) * r, e.Position.Y, e.Position.Z + m.HerdDz + Math.Sin(ang) * r);
        }
        Enter(m, AiState.Wander, Rnd(12f, 20f));
        m.Goal = goal;
        m.HasGoal = true;
        _store.SetDestination(e, goal);   // coherente con la simulación aproximada si se descarga el chunk
    }

    private void StartSocial(Entity e, AiMind m)
    {
        var friend = m.Friend!;
        var fm = m.FriendMind!;
        Enter(fm, AiState.Social, 0f);
        fm.TargetId = e.Id;
        fm.Tick = 0f;
        Enter(m, AiState.Social, 0f);
        m.TargetId = friend.Id;
        m.Tick = 0f;
    }

    private void EndSocial(AiMind m)
    {
        m.SocialCooldown = Rnd(40f, 80f);
        Enter(m, AiState.Idle, 2f);
    }

    // ------------------------------------------------------------------ movimiento

    private void Act(Entity e, AiMind m, NpcSystem.NpcState st, Vec3d local, Vec3d player, out float wishX, out float wishZ)
    {
        wishX = wishZ = 0f;
        double tx = 0, tz = 0, speedFactor = 0;

        switch (m.State)
        {
            case AiState.Flee:
            {
                double ax = local.X - m.ThreatPos.X, az = local.Z - m.ThreatPos.Z, len = Math.Sqrt(ax * ax + az * az);
                if (len < 0.01) { ax = 1; az = 0; len = 1; }
                ax /= len; az /= len;
                double side = (e.Id & 1) == 0 ? 0.35 : -0.35;   // se desvía un poco para no quedar arrinconado
                double rx = ax - az * side, rz = az + ax * side, rl = Math.Sqrt(rx * rx + rz * rz);
                // Huye por donde se pueda: si está acorralado, se agazapa en vez de empujar contra la pared.
                if (Steering.Pick(_world, _table, local, rx / rl, rz / rl, out double fox, out double foz)) { tx = fox; tz = foz; speedFactor = 1.5; }
                break;
            }
            case AiState.Wander:
            {
                if (!m.HasGoal) { Enter(m, AiState.Idle, 2f); break; }
                double gx = _scale.DeltaX(local.X, m.Goal.X), gz = m.Goal.Z - local.Z, len = Math.Sqrt(gx * gx + gz * gz);
                if (len < 1.5) { m.Boredom *= 0.5f; Enter(m, AiState.Idle, Rnd(3f, 8f)); break; }
                if (Steering.Pick(_world, _table, local, gx / len, gz / len, out double wox, out double woz)) { tx = wox; tz = woz; speedFactor = 0.6; }
                else Enter(m, AiState.Idle, Rnd(2f, 5f));   // camino tapado: renuncia al paseo
                break;
            }
            case AiState.Bored:
            {
                if (m.HasGoal)
                {
                    double gx0 = _scale.DeltaX(local.X, m.Goal.X), gz0 = m.Goal.Z - local.Z;
                    if (gx0 * gx0 + gz0 * gz0 < 1.0) m.HasGoal = false;
                }
                if (!m.HasGoal)
                {
                    double ang = _rng.NextDouble() * Math.PI * 2, r = 3 + _rng.NextDouble() * 3;
                    m.Goal = new Vec3d(local.X + Math.Cos(ang) * r, local.Y, local.Z + Math.Sin(ang) * r);
                    m.HasGoal = true;
                }
                double gx = m.Goal.X - local.X, gz = m.Goal.Z - local.Z, len = Math.Sqrt(gx * gx + gz * gz);
                if (len > 0.01) { tx = gx / len; tz = gz / len; speedFactor = 0.5; }
                if (m.HopTimer <= 0f && st.OnGround) { st.Vel.Y = 7f; m.HopTimer = Rnd(1f, 2.5f); }   // saltitos de aburrimiento
                break;
            }
            case AiState.Curious:
            {
                if (m.Arrived) break;
                double gx = player.X - local.X, gz = player.Z - local.Z, len = Math.Sqrt(gx * gx + gz * gz);
                if (len > 3.5) { tx = gx / len; tz = gz / len; speedFactor = 0.7; }
                break;
            }
            case AiState.Return:
            {
                if (!m.HasHome) { Enter(m, AiState.Idle, 1f); break; }
                double gx = _scale.DeltaX(local.X, m.Home.X), gz = m.Home.Z - local.Z, len = Math.Sqrt(gx * gx + gz * gz);
                if (len < 3.0) { Enter(m, AiClock.IsNight && !m.NightOwl ? AiState.Sleep : AiState.Idle, 1f); break; }
                tx = gx / len; tz = gz / len; speedFactor = 0.9;
                break;
            }
            case AiState.Search:
            {
                if (m.Arrived || !m.HasGoal) break;
                double gx = _scale.DeltaX(local.X, m.Goal.X), gz = m.Goal.Z - local.Z, len = Math.Sqrt(gx * gx + gz * gz);
                if (len < 2.0) { m.Arrived = true; m.Timer = Rnd(3f, 6f); break; }   // llega y se queda mirando alrededor
                tx = gx / len; tz = gz / len; speedFactor = 0.8;
                break;
            }
            case AiState.Social:
            {
                if (m.Arrived || !m.PartnerFound) break;
                double gx = m.PartnerPos.X - local.X, gz = m.PartnerPos.Z - local.Z, len = Math.Sqrt(gx * gx + gz * gz);
                if (len > 2.2) { tx = gx / len; tz = gz / len; speedFactor = 0.6; }
                break;
            }
        }

        if (speedFactor <= 0.0) return;
        double speed = Math.Min(e.Speed * speedFactor * StatusEffects.SpeedFactor(e), MaxSpeed);
        wishX = (float)(tx * speed);
        wishZ = (float)(tz * speed);
    }
}
