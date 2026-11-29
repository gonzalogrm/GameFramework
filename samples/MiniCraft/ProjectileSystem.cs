using GF.Core;
using GF.Engine;
using GF.World;
using GF.World.Entities;
using GF.World.Events;
using GF.World.Map;
using GF.World.Voxel;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MiniCraft;

/// <summary>Tipos de proyectil. None = el ataque no dispara nada.</summary>
public enum ProjectileType { None, Bullet, Plasma, Dart, Acid, Arrow }

/// <summary>Un proyectil: velocidad (bloques/s), gravedad (bloques/s²; 0 = recto), tamaño del cubo, color y vida máxima en segundos.</summary>
public sealed record ProjectileDef(string Name, float Speed, float Gravity, float Size, Color Color, float Life);

public static class ProjectileDefs
{
    private static Dictionary<ProjectileType, ProjectileDef> _table = new()
    {
        [ProjectileType.Bullet] = new("bala", 38f, 0f, 0.12f, new Color(255, 230, 120), 1.5f),
        [ProjectileType.Plasma] = new("plasma", 20f, 0f, 0.30f, new Color(80, 255, 210), 3f),
        [ProjectileType.Dart] = new("dardo", 28f, 6f, 0.14f, new Color(190, 255, 90), 2.5f),
        [ProjectileType.Acid] = new("acido", 14f, 18f, 0.28f, new Color(150, 255, 60), 3f),
        [ProjectileType.Arrow] = new("flecha", 40f, 12f, 0.10f, new Color(215, 185, 125), 3f),
    };

    /// <summary>Sustituye la tabla (ai.json). Los tipos que falten usan la bala.</summary>
    public static void Configure(Dictionary<ProjectileType, ProjectileDef> table) => _table = table;

    public static ProjectileDef Get(ProjectileType t) =>
        _table.TryGetValue(t, out var d) ? d : _table.TryGetValue(ProjectileType.Bullet, out var bullet) ? bullet : new("bala", 38f, 0f, 0.12f, new Color(255, 230, 120), 1.5f);
}

/// <summary>
/// Proyectiles de los enemigos a distancia (balas, plasma, ácido...). Cubos de color que vuelan (con gravedad si el tipo la tiene), chocan contra los bloques
/// sólidos y, si alcanzan al jugador, le envían un evento de daño (con el tirador como origen: las espinas lo devuelven). Se simula en el marco local al
/// jugador, como las granadas. NpcSystem lo actualiza y BoxRenderer.Overlay lo dibuja. Solo hilo principal.
/// </summary>
public sealed class ProjectileSystem : IDisposable
{
    private struct Shot
    {
        public Vec3d Pos; public Vector3 Vel; public float Life; public ProjectileType Type; public float Damage; public Entity? Source;
        public StatusKind? Effect; public float EffectAmount, EffectSeconds;
        public bool Friendly; public PlayerState? Owner;   // disparo del jugador: daña a las entidades, no al jugador
    }

    private const int MaxShots = 256;
    private static readonly short[] CubeIdx = { 0,1,2, 0,2,3, 4,6,5, 4,7,6, 0,4,5, 0,5,1, 3,2,6, 3,6,7, 0,3,7, 0,7,4, 1,5,6, 1,6,2 };

    private readonly World<ushort> _world;
    private readonly WorldScale _scale;
    private readonly List<Entity> _scratch = new();
    private readonly BlockTable _table;
    private readonly List<Shot> _shots = new();
    private readonly VertexPositionColor[] _cube = new VertexPositionColor[8];
    private BasicEffect? _fx;

    public ProjectileSystem(World<ushort> world, WorldScale scale)
    {
        _world = world;
        _scale = scale;
        _table = Blocks.Registry.GetTable();
    }

    public int Count => _shots.Count;

    /// <summary>Dispara un proyectil desde 'origin' (marco local) en la dirección 'dir'.</summary>
    public void Fire(Vec3d origin, Vector3 dir, ProjectileType type, float damage, Entity? source,
        StatusKind? effect = null, float effectAmount = 0f, float effectSeconds = 0f)
    {
        if (_shots.Count >= MaxShots || dir.LengthSquared() < 1e-8f) return;
        var def = ProjectileDefs.Get(type);
        dir.Normalize();
        VisualFx.Burst(origin, def.Color, 4, 2.5f, 0.3f, 0.1f, 0.25f);   // fogonazo
        _shots.Add(new Shot { Pos = origin, Vel = dir * def.Speed, Life = def.Life, Type = type, Damage = damage, Source = source,
            Effect = effect, EffectAmount = effectAmount, EffectSeconds = effectSeconds });
    }

    /// <summary>Un disparo del jugador (marco local): daña a la primera entidad que toque y su botín pasa al jugador. speedScale < 1 = disparo flojo.</summary>
    public void FireFriendly(Vec3d origin, Vector3 dir, ProjectileType type, float damage, PlayerState owner, float speedScale = 1f,
        StatusKind? effect = null, float effectAmount = 0f, float effectSeconds = 0f)
    {
        if (_shots.Count >= MaxShots || dir.LengthSquared() < 1e-8f) return;
        var def = ProjectileDefs.Get(type);
        dir.Normalize();
        VisualFx.Burst(origin, def.Color, 4, 2.5f, 0.3f, 0.1f, 0.25f);   // fogonazo
        _shots.Add(new Shot
        {
            Pos = origin, Vel = dir * def.Speed * speedScale, Life = def.Life, Type = type, Damage = damage, Source = null,
            Effect = effect, EffectAmount = effectAmount, EffectSeconds = effectSeconds, Friendly = true, Owner = owner,
        });
    }

    public void Update(float dt, Vec3d player, PlayerState? target, EventHub? hub)
    {
        for (int i = _shots.Count - 1; i >= 0; i--)
        {
            var s = _shots[i];
            var def = ProjectileDefs.Get(s.Type);
            s.Life -= dt;
            bool dead = s.Life <= 0f;

            int steps = Math.Max(1, (int)MathF.Ceiling(s.Vel.Length() * dt / 0.4f));   // pasos cortos: no atraviesa paredes finas
            float sdt = dt / steps;
            for (int k = 0; k < steps && !dead; k++)
            {
                s.Vel.Y -= def.Gravity * sdt;
                s.Pos = new Vec3d(s.Pos.X + s.Vel.X * sdt, s.Pos.Y + s.Vel.Y * sdt, s.Pos.Z + s.Vel.Z * sdt);

                var cell = new CellCoord(IntMath.FloorToInt(s.Pos.X), IntMath.FloorToInt(s.Pos.Y), IntMath.FloorToInt(s.Pos.Z));
                if (_world.GetChunk(_world.Shape.ToChunk(cell)) == null || _table.Defs[_world.GetCell(cell)].Solid)
                { VisualFx.Burst(s.Pos, def.Color, 5, 3f, 1f, 0.1f, 0.35f); dead = true; break; }

                if (!s.Friendly && target != null && hub != null && target.Hp > 0f && HitsPlayer(s.Pos, player, def.Size))
                {
                    hub.Send(target, new GameEvent(GameEvents.Melee, s.Source, s.Damage));
                    VisualFx.Burst(s.Pos, def.Color, 8, 4f, 1.5f, 0.11f, 0.4f);
                    if (s.Effect is { } fx) StatusEffects.ApplyPlayer(fx, s.EffectAmount, s.EffectSeconds, s.Source);
                    dead = true;
                }
                if (!dead && s.Friendly && hub != null && HitEntity(s, def, player, hub)) dead = true;
            }
            if (!dead) VisualFx.Burst(s.Pos, def.Color, 1, 0.05f, 0f, 0.06f, 0.22f);   // estela
            if (dead) _shots.RemoveAt(i); else _shots[i] = s;
        }
    }

    /// <summary>¿Toca el disparo del jugador a alguna entidad? (no a los compañeros ni a los contenedores). Si la toca, le envía el daño.</summary>
    private bool HitEntity(in Shot s, ProjectileDef def, Vec3d player, EventHub hub)
    {
        _scratch.Clear();
        hub.Entities.QueryRadius(new Vec3d(_scale.WrapX(s.Pos.X), s.Pos.Y, s.Pos.Z), 3.0, _scratch);
        Entity? hit = null;
        foreach (var e in _scratch)
        {
            if (e.Tier != SimulationTier.Active || e.Tag == AllyAi.Tag || e.Prototype?.HasComponent("container") == true) continue;
            double ex = player.X + _scale.DeltaX(player.X, e.Position.X), half = (e.Def?.Width ?? 0.6) * 0.5, height = e.Def?.Height ?? 1.8;
            if (Math.Abs(s.Pos.X - ex) < half + def.Size && Math.Abs(s.Pos.Z - e.Position.Z) < half + def.Size &&
                s.Pos.Y > e.Position.Y - def.Size && s.Pos.Y < e.Position.Y + height + def.Size) { hit = e; break; }
        }
        _scratch.Clear();
        if (hit == null) return false;

        float mult = Stealth.Multiplier(hit, player, out bool sneak);   // disparo furtivo: la mitad del extra del golpe
        if (sneak) hub.Notify("Disparo furtivo!");
        hub.Send(hit, new GameEvent(GameEvents.Melee, s.Owner, s.Damage * (1f + (mult - 1f) * 0.5f)));
        if (s.Effect is { } fx && hub.Entities.Contains(hit)) StatusEffects.Apply(hit, fx, s.EffectAmount, s.EffectSeconds, s.Owner);
        AiNoise.Emit(hit.Position, 12f, hit.Id);
        VisualFx.Burst(s.Pos, def.Color, 8, 4f, 1.5f, 0.11f, 0.4f);
        return true;
    }

    private static bool HitsPlayer(Vec3d p, Vec3d feet, float size) =>
        Math.Abs(p.X - feet.X) < 0.3 + size && Math.Abs(p.Z - feet.Z) < 0.3 + size && p.Y > feet.Y - size && p.Y < feet.Y + 1.8 + size;

    /// <summary>Dibuja los proyectiles como cubos de color (origen flotante). Lo llama BoxRenderer tras las entidades.</summary>
    public void Draw(ICamera3D camera, GraphicsDevice device)
    {
        if (_shots.Count == 0) return;
        _fx ??= new BasicEffect(device) { VertexColorEnabled = true, TextureEnabled = false, LightingEnabled = false, FogEnabled = false };
        var origin = camera.Position;
        _fx.World = Matrix.Identity;
        _fx.View = camera.ViewRelativeTo(origin);
        _fx.Projection = camera.Projection;
        _fx.CurrentTechnique.Passes[0].Apply();
        device.BlendState = BlendState.Opaque;
        device.DepthStencilState = DepthStencilState.Default;
        device.RasterizerState = RasterizerState.CullNone;

        foreach (var s in _shots)
        {
            var def = ProjectileDefs.Get(s.Type);
            var center = new Vector3((float)(s.Pos.X - origin.X), (float)(s.Pos.Y - origin.Y), (float)(s.Pos.Z - origin.Z));
            float h = def.Size * 0.5f;
            for (int k = 0; k < 8; k++)
                _cube[k] = new VertexPositionColor(center + new Vector3((k & 1) == 0 ? -h : h, (k & 2) == 0 ? -h : h, (k & 4) == 0 ? -h : h), def.Color);
            device.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _cube, 0, 8, CubeIdx, 0, 12);
        }
        device.RasterizerState = RasterizerState.CullCounterClockwise;
    }

    public void Dispose() => _fx?.Dispose();
}
