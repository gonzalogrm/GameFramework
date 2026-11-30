using GF.Core;
using GF.Engine;
using GF.World;
using GF.World.Entities;
using GF.World.Events;
using GF.World.Map;
using GF.World.Voxel;
using Microsoft.Xna.Framework;

namespace MiniCraft;

/// <summary>
/// IA de los NPC. Las entidades activas (chunks cargados) caminan con física voxel; las aproximadas las mueve el
/// EntityStore en línea recta. Aquí solo hay lógica de juego: elegir destinos, y la física de las activas.
/// Las activas se simulan en coordenadas LOCALES al jugador (sin envolver), porque son las de los chunks cargados.
/// Orden de mando de cada entidad activa: EnemyAi (enemigos) > GuardAi (guardas) > AiBrain (criaturas pacíficas, con estados) > destino del almacén.
/// </summary>
public sealed class NpcSystem
{
    internal sealed class NpcState
    {
        public Vector3 Vel;
        public bool OnGround;
        public bool NeedsUnstuck = true;
        // IA de los enemigos (EnemyAi): camino planificado, replanificación y enfriamiento del ataque.
        public List<CellCoord>? Path;
        public int PathIndex;
        public float RepathTimer;
        public float AttackCooldown;
        public float ThinkTimer;   // tick de los componentes de lo que lleva equipado
        /// <summary>Estado y memoria de la IA de estados (AiBrain).</summary>
        public AiMind Mind = new();
        // Atasco: quiere avanzar y no se mueve (StuckTimer); entonces rodea el obstáculo de lado (AvoidTimer, AvoidSide).
        public float StuckTimer, AvoidTimer, SinceStuck;
        public int AvoidSide = 1;
    }

    private const double MaxActiveSpeed = 10.0;   // por encima, la física por pasos atravesaría bloques

    private static readonly string[] VillagerNames =
        { "Roser", "Ovejo", "Cona", "Manek", "Hernan", "Pablo", "Oriol", "Carmen", "Pazaco" };
    private static readonly string[] DogNames = { "Pixel", "Lola", "Toby", "Nala", "Thor", "Luna", "Bruno", "Kira" };

    private readonly EntityStore _store;
    private readonly World<ushort> _world;
    private readonly MiniCraftClimate _climate;
    private readonly WorldScale _scale;
    private readonly Func<World<MapCell>?> _map;
    private readonly Random _rng;
    private readonly List<Entity> _scratch = new();
    private EnemyAi? _ai;
    private GuardAi? _guards;
    private AiBrain? _brain;
    private PredatorAi? _predators;
    private AllyAi? _allies;
    private PlayerRanged? _ranged;
    private PlayerAbilities? _abilities;
    private PlayerStealth? _stealth;
    private float _allyTimer;

    /// <summary>Proyectiles de los enemigos a distancia (se actualizan aquí y los dibuja BoxRenderer.Overlay).</summary>
    public ProjectileSystem Projectiles { get; }

    /// <summary>Efectos visuales del combate (marcas de aviso, partículas); dibuja también los proyectiles.</summary>
    public VisualFx Fx { get; }

    /// <summary>El jugador, objetivo de los enemigos. Asígnalo junto con Events para activar la IA de combate.</summary>
    public PlayerState? Player { get; set; }
    public EventHub? Events { get; set; }
    private readonly List<Entity> _collisionScratch = new();

    public NpcSystem(EntityStore store, World<ushort> world, MiniCraftClimate climate, WorldScale scale,
        Func<World<MapCell>?> map, int seed)
    {
        _store = store; _world = world; _climate = climate; _scale = scale; _map = map;
        _rng = new Random(seed ^ 0x4E50C);
        store.Activated += OnActivated;
        store.Deactivated += e => e.Data = null;
        store.Arrived += OnArrived;
        AiNoise.Clear();   // los ruidos de otro mundo no valen aquí
        Projectiles = new ProjectileSystem(world, scale);
        Fx = new VisualFx(store, scale, Projectiles);
        BoxRenderer.Overlay = Fx.Draw;
        TurretType.Ensure();   // la torreta desplegable es un tipo de entidad registrado en código
    }

    // ------------------------------------------------------------------ eventos del almacén

    private void OnActivated(Entity e)
    {
        e.Data = new NpcState();
        // La posición Y de una entidad aproximada es solo una interpolación: al activarse, a la altura del suelo.
        _store.Move(e, new Vec3d(e.Position.X, GroundY(e.Position.X, e.Position.Z), e.Position.Z));
    }

    private void OnArrived(Entity e)
    {
        if (e.Tag == AllyAi.Tag) { _store.SetDestination(e, null); return; }   // el compañero espera hasta que se le dé otro destino
        if (GuardAi.IsGuard(e)) { _store.SetDestination(e, GuardAi.PatrolTarget(e, GroundY)); return; }
        if (e.TypeId == EntityTypes.Caravan && TryPickLandDestination(e.Position, 8, out var dest))
            _store.SetDestination(e, dest);
        else
            _store.SetDestination(e, WanderTarget(e.Position));
    }

    private double GroundY(double x, double z)
    {
        int h = MiniCraftClimate.ToBlockHeight(_climate.Sample((int)Math.Floor(x), (int)Math.Floor(z)).Height);
        return Math.Max(h, _climate.SeaLevel) + 2.0;
    }

    private Vec3d WanderTarget(Vec3d from)
    {
        double angle = _rng.NextDouble() * Math.PI * 2, r = 8 + _rng.NextDouble() * 32;
        double x = from.X + Math.Cos(angle) * r, z = from.Z + Math.Sin(angle) * r;
        return new Vec3d(x, GroundY(x, z), z);
    }

    private static bool IsLand(MapCell c) =>
        c.WaterFraction < 0.3f && c.Temperature > 0.15f && c.Biome != Biomes.Mountains && c.Biome != Biomes.SnowPeaks;

    /// <summary>Elige el centro (con algo de dispersión) de una región de tierra cercana del mapamundi.</summary>
    private bool TryPickLandDestination(Vec3d from, int regionRadius, out Vec3d destination)
    {
        destination = default;
        var map = _map();
        if (map == null) return false;

        var (rx, rz) = _scale.RegionOf((int)Math.Floor(from.X), (int)Math.Floor(from.Z));
        for (int attempt = 0; attempt < 20; attempt++)
        {
            int nz = rz + _rng.Next(-regionRadius, regionRadius + 1);
            if (nz < 0 || nz >= _scale.MapHeight) continue;
            int nx = ((rx + _rng.Next(-regionRadius, regionRadius + 1)) % _scale.MapWidth + _scale.MapWidth) % _scale.MapWidth;
            if (!IsLand(map.GetCell(new CellCoord(nx, nz, 0)))) continue;

            var c = _scale.RegionCenter(nx, nz);
            double x = c.X + _rng.Next(-200, 201), z = c.Z + _rng.Next(-200, 201);
            destination = new Vec3d(x, GroundY(x, z), z);
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ población inicial

    /// <summary>Aldeanos alrededor del jugador y caravanas repartidas por tierras del mapa (cantidades en WorldSettings).</summary>
    public void SpawnInitial(Vec3d player)
    {
        var villager = EntityTypes.Registry.Get(EntityTypes.Villager);
        for (int i = 0; i < _climate.Settings.Villagers; i++)
        {
            double angle = _rng.NextDouble() * Math.PI * 2, r = 6 + _rng.NextDouble() * 20;
            double x = player.X + Math.Cos(angle) * r, z = player.Z + Math.Sin(angle) * r;
            var pos = new Vec3d(x, GroundY(x, z), z);
            var e = _store.Spawn(EntityTypes.Villager, pos, villager.DefaultSpeed);
            e.Set("name", VillagerNames[_rng.Next(VillagerNames.Length)]);   // lo único propio de cada aldeano; el resto, del prototipo
            _store.SetDestination(e, WanderTarget(pos));
        }

        var dog = EntityTypes.Registry.Get(EntityTypes.Dog);
        for (int i = 0; i < 4; i++)
        {
            double angle = _rng.NextDouble() * Math.PI * 2, r = 4 + _rng.NextDouble() * 12;
            double x = player.X + Math.Cos(angle) * r, z = player.Z + Math.Sin(angle) * r;
            var pos = new Vec3d(x, GroundY(x, z), z);
            var e = _store.Spawn(EntityTypes.Dog, pos, dog.DefaultSpeed);
            e.Set("name", DogNames[_rng.Next(DogNames.Length)]);
            _store.SetDestination(e, WanderTarget(pos));
        }

        var map = _map();
        if (map == null) return;
        var caravan = EntityTypes.Registry.Get(EntityTypes.Caravan);
        int spawned = 0;
        for (int tries = 0; tries < 3000 && spawned < _climate.Settings.Caravans; tries++)
        {
            int rx = _rng.Next(_scale.MapWidth), rz = _rng.Next(_scale.MapHeight);
            if (!IsLand(map.GetCell(new CellCoord(rx, rz, 0)))) continue;

            var c = _scale.RegionCenter(rx, rz);
            double x = c.X + _rng.Next(-200, 201), z = c.Z + _rng.Next(-200, 201);
            var pos = new Vec3d(x, GroundY(x, z), z);
            if (!TryPickLandDestination(pos, 8, out var dest)) continue;

            var e = _store.Spawn(EntityTypes.Caravan, pos, caravan.DefaultSpeed);
            _store.SetDestination(e, dest);
            spawned++;
        }
    }

    // ------------------------------------------------------------------ física de las activas

    /// <summary>Da un destino de paseo a una entidad (la IA de los enemigos lejanos es solo vagar).</summary>
    public void BeginWander(Entity e) => _store.SetDestination(e, WanderTarget(e.Position));

    public void Update(float dt, Vec3d player)
    {
        _ai ??= new EnemyAi(_world, _scale) { Projectiles = Projectiles };
        _guards ??= new GuardAi(_store, _scale);
        _predators ??= new PredatorAi(_store, _world, _scale);
        _allies ??= new AllyAi(_store, _scale);
        _brain ??= new AiBrain(_store, _world, _scale, WanderTarget);
        _ai.BeginFrame();
        if ((_allyTimer += dt) >= 1f)   // los compañeros lejanos (sin chunk cargado) se dirigen a donde está el jugador
        {
            _allyTimer = 0f;
            var meet = new Vec3d(_scale.WrapX(player.X), player.Y, player.Z);
            foreach (var ally in _store.All.Where(x => x.Tag == AllyAi.Tag && x.Tier != SimulationTier.Active).ToList()) _store.SetDestination(ally, meet);
        }
        Projectiles.Update(dt, player, Player, Events);
        Fx.Update(dt, player);
        if (Events != null && MiniCraftGame.Instance is { } dbg && dbg.Input.Pressed("AiDebug")) AiDebug.Toggle(Events);   // F4
        (_stealth ??= new PlayerStealth(_scale)).Update(dt);   // pasos del jugador: ruido que oyen los enemigos
        if (Events != null && Player != null && MiniCraftGame.Instance is { } game && FirstPersonCamera.Latest is { } camera)
            (_ranged ??= new PlayerRanged(_scale)).Update(game.Input, dt, camera, Projectiles, Player, Events);   // disparos del jugador (tecla R)
        if (Events != null && Player != null && MiniCraftGame.Instance is { } game2 && FirstPersonCamera.Latest is { } camera2)
            (_abilities ??= new PlayerAbilities(_scale, _world, _store)).Update(game2.Input, dt, camera2, Player, Events, player);   // habilidades del jugador (Z Q J K L)
        if (Events != null) StatusEffects.Process(dt, Events, Player);   // quemaduras, venenos y caducidad de los efectos
        _scratch.Clear();
        _scratch.AddRange(_store.Active);   // copia: Move/NotifyArrived pueden cambiar el conjunto

        foreach (var e in _scratch)
        {
            if (e.Tier != SimulationTier.Active) continue;
            if (SummonRules.Expired(e, _store.Time)) { _store.Remove(e); continue; }   // drones y torretas invocados duran un tiempo
            var state = e.Data as NpcState;
            if (state == null) { state = new NpcState(); e.Data = state; }

            var def = EntityTypes.Registry.Get(e.TypeId);
            var size = new Vector3(def.Width, def.Height, def.Width);

            // A coordenadas locales al jugador (las de los chunks cargados, sin envolver).
            var local = new Vec3d(player.X + _scale.DeltaX(player.X, e.Position.X), e.Position.Y, e.Position.Z);
            if (!ColumnLoaded(local)) continue;

            if (state.NeedsUnstuck)
            {
                for (int i = 0; i < 64 && VoxelPhysics.Overlaps(_world, Blocks.Registry, local, size); i++)
                    local = local with { Y = local.Y + 1.0 };
                state.NeedsUnstuck = false;
            }

            float wishX = 0, wishZ = 0;
            // Enemigos: si el jugador está cerca los gobierna EnemyAi (A* y ataque); si no, vagan como el resto.
            bool engaged;
            if (StatusEffects.IsStunned(e))   // aturdido: quieto y sin actuar (se interrumpe un golpe a medio preparar)
            {
                state.Mind.AttackPhase = 0;
                if (state.Mind.State == AiState.Cast) { state.Mind.State = AiState.Chase; state.Mind.CastingAbility = null; }   // el aturdimiento interrumpe la habilidad
                engaged = true;
            }
            else if (StatusEffects.Has(e, StatusKind.Terror))   // miedo mental: huye del jugador a la desbandada
            {
                TerrorFlee(e, local, player, out wishX, out wishZ);
                engaged = true;
            }
            else engaged = Player != null && Events != null && _ai!.Think(e, state, local, player, Player, Events, dt, out wishX, out wishZ);
            if (!engaged && Events != null) engaged = _guards.Think(e, state, local, Events, dt, out wishX, out wishZ);
            // Compañeros del jugador (perros...): siguen, esperan y atacan a los enemigos cercanos.
            if (!engaged && Events != null) engaged = _allies.Think(e, state, local, player, Events, dt, out wishX, out wishZ);
            // Depredadores de la fauna: cazan herbívoros (acechan, persiguen, muerden).
            if (!engaged) engaged = _predators.Think(e, state, local, player, dt, out wishX, out wishZ);
            // Criaturas pacíficas: máquina de estados (parado, paseando, curioso, conversando, huyendo...).
            if (!engaged) engaged = _brain.Think(e, state, local, player, dt, out wishX, out wishZ);
            if (!engaged && e.Destination == null && e.Prototype?.Is(EntityTypes.EnemyProto) == true) _store.SetDestination(e, WanderTarget(e.Position));
            if (!engaged && e.Destination is { } d)
            {
                double dx = _scale.DeltaX(local.X, d.X), dz = d.Z - local.Z;
                double dist = Math.Sqrt(dx * dx + dz * dz);
                if (dist < 1.5) _store.NotifyArrived(e);
                else
                {
                    double speed = Math.Min(e.Speed * StatusEffects.SpeedFactor(e), MaxActiveSpeed);
                    wishX = (float)(dx / dist * speed);
                    wishZ = (float)(dz / dist * speed);
                }
            }

            if (state.AvoidTimer > 0f)   // se atascó hace un momento: rodea el obstáculo andando de lado
            {
                state.AvoidTimer -= dt;
                (wishX, wishZ) = (-wishZ * state.AvoidSide, wishX * state.AvoidSide);
            }
            state.Vel.X = wishX;
            state.Vel.Z = wishZ;
            state.Vel.Y -= 28f * dt;

            var before = local;
            var delta = new Vec3d(state.Vel.X * dt, state.Vel.Y * dt, state.Vel.Z * dt);
            // Escalón automático de 1 bloque al andar: ya no saltan sin parar contra cualquier pared (solo suben lo que se puede subir).
            local = VoxelPhysics.MoveAndCollide(_world, Blocks.Registry, local, size, delta, out var flags, state.OnGround ? 1.0 : 0.0);
            state.OnGround = (flags & CollisionFlags.Ground) != 0;
            if ((flags & CollisionFlags.Y) != 0) state.Vel.Y = 0;

            // Atasco: quiere avanzar y no se mueve (lejos del jugador, que sí empuja a los que le rodean).
            state.SinceStuck += dt;
            double wishLen = Math.Sqrt(wishX * wishX + wishZ * wishZ);
            double moved = Math.Sqrt((local.X - before.X) * (local.X - before.X) + (local.Z - before.Z) * (local.Z - before.Z));
            double sdx = local.X - player.X, sdz = local.Z - player.Z;
            if (wishLen > 0.5 && moved < wishLen * dt * 0.25 && sdx * sdx + sdz * sdz > 4.0) state.StuckTimer += dt;
            else state.StuckTimer = Math.Max(0f, state.StuckTimer - dt * 2f);
            if (state.StuckTimer > 0.8f)
            {
                state.StuckTimer = 0f;
                state.Path = null;
                state.RepathTimer = 0f;
                state.AvoidTimer = 0.7f;
                state.AvoidSide = _rng.Next(2) == 0 ? 1 : -1;
                if (state.SinceStuck > 6f) state.Mind.StuckCount = 0;
                state.SinceStuck = 0f;
                if (++state.Mind.StuckCount >= 3)   // tres atascos seguidos: cambia de destino y la IA abandona el objetivo
                {
                    state.Mind.StuckCount = 0;
                    state.Mind.GiveUp = true;
                    if (e.Destination != null) _store.SetDestination(e, WanderTarget(e.Position));
                }
            }

            // Solidez: ni se atraviesan entre sí ni atraviesan al jugador (que es el 'obstáculo' extra, en el mismo marco local).
            var pushed = EntityCollision.PushOut(_store, _scale, local, def.Width, def.Height, e, _collisionScratch, out bool onEntity, player);
            if (pushed != local)
            {
                local = VoxelPhysics.MoveAndCollide(_world, Blocks.Registry, local, size, pushed - local, out _);
                if (onEntity) { state.OnGround = true; if (state.Vel.Y < 0) state.Vel.Y = 0; }
            }

            // Los componentes de lo equipado (regeneración...) hacen su tick una vez por segundo; solo cuesta mirar sus ranuras.
            if (Events != null && e.GearSlotCount > 0 && (state.ThinkTimer += dt) >= 1f)
            {
                ItemBehaviors.Think(e, state.ThinkTimer, Events);
                state.ThinkTimer = 0f;
            }

            _store.Move(e, local);   // vuelve a coordenadas canónicas
        }
        _scratch.Clear();
    }

    private void TerrorFlee(Entity e, Vec3d local, Vec3d player, out float wishX, out float wishZ)
    {
        wishX = wishZ = 0f;
        double ax = local.X - player.X, az = local.Z - player.Z, len = Math.Sqrt(ax * ax + az * az);
        if (len < 0.01) { ax = 1; az = 0; len = 1; }
        double speed = Math.Min(e.Speed * 1.4 * StatusEffects.SpeedFactor(e), MaxActiveSpeed);
        if (!Steering.Pick(_world, Blocks.Registry.GetTable(), local, ax / len, az / len, out double ox, out double oz)) return;   // acorralado: se queda paralizado
        wishX = (float)(ox * speed);
        wishZ = (float)(oz * speed);
    }

    private bool ColumnLoaded(Vec3d local)
    {
        var cc = _world.Shape.ToChunk(new CellCoord((int)Math.Floor(local.X), 0, (int)Math.Floor(local.Z)));
        for (int cy = 0; cy < _climate.Settings.VerticalChunks; cy++)
            if (_world.GetChunk(new ChunkCoord(cc.X, cy, cc.Z)) == null) return false;
        return true;
    }
}
