using GF.Core;
using GF.Engine;
using GF.World;
using GF.World.Entities;
using GF.World.Map;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MiniCraft;

/// <summary>
/// Efectos visuales del combate, dibujados tras las entidades (BoxRenderer.Overlay): los proyectiles, las marcas en el suelo que avisan de los ataques
/// (círculo del golpe de área, cuña del barrido, láser del que apunta) y las partículas (fogonazos, impactos, ondas, chispas de habilidades y de estados).
/// Todo en el marco local al jugador, como los proyectiles. Las partículas se piden con VisualFx.Burst / Ring desde cualquier sitio (no hacen nada si no hay mundo abierto).
/// </summary>
public sealed class VisualFx : IDisposable
{
    public static VisualFx? Current { get; private set; }

    private struct Particle
    {
        public Vec3d Pos; public Vector3 Vel; public float Life, MaxLife, Size, Gravity; public Color Color;
    }

    private const int MaxParticles = 600;
    private static readonly short[] CubeIdx = { 0,1,2, 0,2,3, 4,6,5, 4,7,6, 0,4,5, 0,5,1, 3,2,6, 3,6,7, 0,3,7, 0,7,4, 1,5,6, 1,6,2 };

    private readonly EntityStore _store;
    private readonly WorldScale _scale;
    private readonly ProjectileSystem _projectiles;
    private readonly List<Particle> _p = new();
    private readonly Random _rng = new(2024);
    private readonly VertexPositionColor[] _pv = new VertexPositionColor[MaxParticles * 8];
    private readonly short[] _pi = new short[MaxParticles * 36];
    private readonly VertexPositionColor[] _tri = new VertexPositionColor[1536];
    private readonly VertexPositionColor[] _lin = new VertexPositionColor[256];
    private int _triN, _linN;
    private Vec3d _player;
    private float _emitTimer;
    private BasicEffect? _fx;
    private GraphicsDevice? _device;

    public VisualFx(EntityStore store, WorldScale scale, ProjectileSystem projectiles)
    {
        _store = store; _scale = scale; _projectiles = projectiles;
        for (int i = 0; i < MaxParticles; i++)
            for (int k = 0; k < 36; k++) _pi[i * 36 + k] = (short)(i * 8 + CubeIdx[k]);
        Current = this;
    }

    // ------------------------------------------------------------------ API

    /// <summary>Un estallido de partículas en una posición (marco local al jugador).</summary>
    public static void Burst(Vec3d pos, Color color, int count, float speed, float up = 0f, float size = 0.12f, float life = 0.5f) =>
        Current?.Emit(pos, color, count, speed, up, size, life, 6f);

    /// <summary>Una onda de partículas que se expande por el suelo hasta 'radius'.</summary>
    public static void Ring(Vec3d center, Color color, float radius, int count) => Current?.EmitRing(center, color, radius, count);

    private Vec3d Local(Entity e) => new(_player.X + _scale.DeltaX(_player.X, e.Position.X), e.Position.Y, e.Position.Z);

    private float R() => (float)_rng.NextDouble();

    private void Emit(Vec3d pos, Color color, int count, float speed, float up, float size, float life, float gravity)
    {
        for (int i = 0; i < count && _p.Count < MaxParticles; i++)
        {
            double ang = _rng.NextDouble() * Math.PI * 2;
            float sp = speed * (0.4f + 0.6f * R());
            _p.Add(new Particle
            {
                Pos = pos, Vel = new Vector3((float)Math.Cos(ang) * sp, up * (0.5f + 0.5f * R()), (float)Math.Sin(ang) * sp),
                Life = life, MaxLife = life, Size = size, Gravity = gravity, Color = color,
            });
        }
    }

    private void EmitRing(Vec3d center, Color color, float radius, int count)
    {
        float life = 0.5f;
        for (int i = 0; i < count && _p.Count < MaxParticles; i++)
        {
            double ang = Math.PI * 2 * i / count;
            float sp = radius / life;
            _p.Add(new Particle
            {
                Pos = new Vec3d(center.X, center.Y + 0.15, center.Z), Vel = new Vector3((float)Math.Cos(ang) * sp, 0.3f, (float)Math.Sin(ang) * sp),
                Life = life, MaxLife = life, Size = 0.16f, Gravity = 0f, Color = color,
            });
        }
    }

    // ------------------------------------------------------------------ simulación

    public void Update(float dt, Vec3d player)
    {
        _player = player;

        for (int i = _p.Count - 1; i >= 0; i--)
        {
            var p = _p[i];
            p.Life -= dt;
            if (p.Life <= 0f) { _p.RemoveAt(i); continue; }
            p.Vel.Y -= p.Gravity * dt;
            p.Pos = new Vec3d(p.Pos.X + p.Vel.X * dt, p.Pos.Y + p.Vel.Y * dt, p.Pos.Z + p.Vel.Z * dt);
            _p[i] = p;
        }

        // Partículas de los estados y de las habilidades en preparación, cada 0,12 s y solo cerca del jugador.
        if ((_emitTimer += dt) < 0.12f) return;
        _emitTimer = 0f;
        foreach (var e in _store.Active)
        {
            var c = Local(e);
            double dx = c.X - _player.X, dz = c.Z - _player.Z;
            if (dx * dx + dz * dz > 40.0 * 40.0) continue;
            double h = e.Def?.Height ?? 1.8;
            Vec3d At(double fy) => new(c.X + (R() - 0.5f) * 0.5, c.Y + h * fy, c.Z + (R() - 0.5f) * 0.5);

            if (StatusEffects.Has(e, StatusKind.Burn)) Emit(At(R() * 0.8), new Color(255, 140, 40), 1, 0.4f, 1.8f, 0.14f, 0.5f, -3f);
            if (StatusEffects.Has(e, StatusKind.Poison)) Emit(At(R()), new Color(120, 230, 70), 1, 0.2f, 1.0f, 0.1f, 0.7f, -1f);
            if (StatusEffects.Has(e, StatusKind.Stun)) Emit(At(1.05), new Color(255, 235, 90), 1, 1.0f, 0.2f, 0.1f, 0.4f, 0f);
            if (StatusEffects.Has(e, StatusKind.Terror)) Emit(At(R()), new Color(180, 100, 240), 1, 0.8f, 0.5f, 0.1f, 0.5f, 0f);
            if (StatusEffects.Has(e, StatusKind.Shield)) Emit(At(R()), new Color(110, 180, 255), 1, 0.9f, 0.3f, 0.09f, 0.4f, 0f);
            if (e.Data is NpcSystem.NpcState ns && ns.Mind.AttackPhase == 2) Emit(At(0.1), new Color(80, 220, 255), 2, 0.7f, 2.2f, 0.1f, 0.6f, -1f);
        }
    }

    // ------------------------------------------------------------------ dibujo

    public void Draw(ICamera3D camera, GraphicsDevice device)
    {
        _projectiles.Draw(camera, device);
        _device = device;
        _fx ??= new BasicEffect(device) { VertexColorEnabled = true, TextureEnabled = false, LightingEnabled = false, FogEnabled = false };
        var origin = camera.Position;
        _fx.World = Matrix.Identity;
        _fx.View = camera.ViewRelativeTo(origin);
        _fx.Projection = camera.Projection;
        _fx.CurrentTechnique.Passes[0].Apply();

        // Marcas de aviso: translúcidas, leen la profundidad sin escribirla.
        device.BlendState = BlendState.NonPremultiplied;
        device.DepthStencilState = DepthStencilState.DepthRead;
        device.RasterizerState = RasterizerState.CullNone;
        Telegraphs(origin);
        FlushTri();
        FlushLines();

        // Partículas: cubos que se encogen al apagarse.
        if (_p.Count > 0)
        {
            device.BlendState = BlendState.Opaque;
            device.DepthStencilState = DepthStencilState.Default;
            int n = _p.Count;
            for (int i = 0; i < n; i++)
            {
                var p = _p[i];
                var c = new Vector3((float)(p.Pos.X - origin.X), (float)(p.Pos.Y - origin.Y), (float)(p.Pos.Z - origin.Z));
                float h = p.Size * 0.5f * (p.Life / p.MaxLife);
                for (int k = 0; k < 8; k++)
                    _pv[i * 8 + k] = new VertexPositionColor(c + new Vector3((k & 1) == 0 ? -h : h, (k & 2) == 0 ? -h : h, (k & 4) == 0 ? -h : h), p.Color);
            }
            device.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _pv, 0, n * 8, _pi, 0, n * 12);
        }
        device.RasterizerState = RasterizerState.CullCounterClockwise;
    }

    private void Telegraphs(Vec3d origin)
    {
        foreach (var e in _store.Active)
        {
            if (e.Data is not NpcSystem.NpcState ns || ns.Mind.AttackPhase != 1) continue;
            var m = ns.Mind;
            var atk = AttackCatalog.For(e);
            var c = Local(e);
            float p = atk.Windup > 0f ? Math.Clamp(1f - m.WindTimer / atk.Windup, 0f, 1f) : 1f;
            var center = new Vector3((float)(c.X - origin.X), (float)(c.Y + 0.08 - origin.Y), (float)(c.Z - origin.Z));

            switch (atk.Kind)
            {
                case AttackKind.Area:
                    Fan(center, 0f, MathF.Tau, atk.Radius, 28, new Color(255, 60, 40, (int)(40 + 110 * p)));
                    Circle(center, atk.Radius, 28, new Color(255, 120, 90, 230));
                    break;
                case AttackKind.Cone:
                {
                    float a0 = MathF.Atan2(m.AimZ, m.AimX), half = atk.Arc * 0.5f * MathF.PI / 180f;
                    Fan(center, a0 - half, a0 + half, atk.Range, 12, new Color(255, 80, 40, (int)(40 + 120 * p)));
                    break;
                }
                case AttackKind.Ranged:   // láser: te está apuntando
                {
                    var muzzle = center + new Vector3(0f, (float)((e.Def?.Height ?? 1.8) * 0.75), 0f);
                    var end = muzzle + new Vector3(m.AimX, 0f, m.AimZ) * m.AimDist + new Vector3(0f, 0.3f, 0f);
                    int alpha = (int)(120 + 120 * MathF.Abs(MathF.Sin((float)AiNoise.Now * 18f)));
                    Line(muzzle, end, new Color(255, 40, 40, alpha));
                    break;
                }
            }
        }
    }

    private void Fan(Vector3 center, float a0, float a1, float radius, int segments, Color color)
    {
        for (int i = 0; i < segments; i++)
        {
            float u = a0 + (a1 - a0) * i / segments, v = a0 + (a1 - a0) * (i + 1) / segments;
            AddTri(center, center + new Vector3(MathF.Cos(u) * radius, 0f, MathF.Sin(u) * radius), center + new Vector3(MathF.Cos(v) * radius, 0f, MathF.Sin(v) * radius), color);
        }
    }

    private void Circle(Vector3 center, float radius, int segments, Color color)
    {
        for (int i = 0; i < segments; i++)
        {
            float u = MathF.Tau * i / segments, v = MathF.Tau * (i + 1) / segments;
            Line(center + new Vector3(MathF.Cos(u) * radius, 0f, MathF.Sin(u) * radius), center + new Vector3(MathF.Cos(v) * radius, 0f, MathF.Sin(v) * radius), color);
        }
    }

    private void AddTri(Vector3 a, Vector3 b, Vector3 c, Color color)
    {
        if (_triN + 3 > _tri.Length) FlushTri();
        _tri[_triN++] = new VertexPositionColor(a, color);
        _tri[_triN++] = new VertexPositionColor(b, color);
        _tri[_triN++] = new VertexPositionColor(c, color);
    }

    private void Line(Vector3 a, Vector3 b, Color color)
    {
        if (_linN + 2 > _lin.Length) FlushLines();
        _lin[_linN++] = new VertexPositionColor(a, color);
        _lin[_linN++] = new VertexPositionColor(b, color);
    }

    private void FlushTri()
    {
        if (_triN == 0 || _device == null) return;
        _device.DrawUserPrimitives(PrimitiveType.TriangleList, _tri, 0, _triN / 3);
        _triN = 0;
    }

    private void FlushLines()
    {
        if (_linN == 0 || _device == null) return;
        _device.DrawUserPrimitives(PrimitiveType.LineList, _lin, 0, _linN / 2);
        _linN = 0;
    }

    public void Dispose()
    {
        _fx?.Dispose();
        if (ReferenceEquals(Current, this)) Current = null;
    }
}
