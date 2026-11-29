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
/// Habilidades del jugador (retrofuturismo: tecnología, psiónica y mutación). Cada una gasta energía (PlayerState.Energy, que se regenera sola) y tiene su recarga:
///   Z  Escudo de energía (tecnología)     absorbe 10 de daño durante 15 s.
///   Q  Pulso EMP (tecnología)             aturde y ralentiza a lo que haya a 7 bloques; a las máquinas las aturde más y las daña.
///   J  Empuje telequinético (psiónica)    lanza lejos, con un poco de daño, a lo que tengas delante a 8 bloques.
///   K  Curación psiónica (psiónica)       te cura 8 y cura 8 a tus compañeros cercanos.
///   L  Salto mutante (mutación)           un gran salto hacia donde miras.
/// </summary>
internal sealed class PlayerAbilities
{
    public const float EnergyRegen = 5f;   // por segundo

    private static readonly (string Action, string Name, float Cost, float Cooldown)[] Skills =
    {
        ("Skill1", "Escudo de energia", 25f, 20f),
        ("Skill2", "Pulso EMP", 30f, 15f),
        ("Skill3", "Empuje telequinetico", 25f, 8f),
        ("Skill4", "Curacion psionica", 35f, 12f),
        ("Skill5", "Salto mutante", 15f, 4f),
    };

    private readonly WorldScale _scale;
    private readonly World<ushort> _world;
    private readonly EntityStore _store;
    private readonly float[] _cd = new float[5];
    private readonly List<Entity> _scratch = new();
    private bool _introduced;

    public PlayerAbilities(WorldScale scale, World<ushort> world, EntityStore store)
    {
        _scale = scale; _world = world; _store = store;
    }

    public void Update(InputService input, float dt, FirstPersonCamera cam, PlayerState p, EventHub hub, Vec3d pos)
    {
        p.Energy = MathF.Min(p.MaxEnergy, p.Energy + EnergyRegen * dt);
        for (int i = 0; i < _cd.Length; i++) _cd[i] -= dt;
        if (!_introduced)
        {
            _introduced = true;
            hub.Notify("Habilidades: Z escudo, Q EMP, J empuje, K curar, L salto  |  R dispara el arma a distancia");
        }
        if (p.Hp <= 0f || !input.MouseCaptured) return;
        for (int i = 0; i < Skills.Length; i++)
            if (input.Pressed(Skills[i].Action)) Cast(i, cam, p, hub, pos);
    }

    /// <summary>Entidades activas a menos de 'radius' del jugador (sin contenedores; los compañeros solo si se piden).</summary>
    private List<Entity> Nearby(Vec3d pos, double radius, bool allies)
    {
        _scratch.Clear();
        _store.QueryRadius(new Vec3d(_scale.WrapX(pos.X), pos.Y, pos.Z), radius, _scratch);
        _scratch.RemoveAll(e => e.Tier != SimulationTier.Active || e.Prototype?.HasComponent("container") == true || (e.Tag == AllyAi.Tag) != allies);
        return _scratch;
    }

    private void Cast(int i, FirstPersonCamera cam, PlayerState p, EventHub hub, Vec3d pos)
    {
        var (_, name, cost, cooldown) = Skills[i];
        if (_cd[i] > 0f) { hub.Notify($"{name}: recargando ({_cd[i]:0.#} s)"); return; }
        if (p.Energy < cost) { hub.Notify($"{name}: energia insuficiente ({p.Energy:0}/{cost:0})"); return; }
        p.Energy -= cost;
        _cd[i] = cooldown;

        var fwd = cam.Forward;
        var flat = new Vector3(fwd.X, 0f, fwd.Z);
        flat = flat.LengthSquared() < 1e-4f ? Vector3.UnitZ : Vector3.Normalize(flat);
        var chest = new Vec3d(pos.X, pos.Y + 1.0, pos.Z);
        var canonical = new Vec3d(_scale.WrapX(pos.X), pos.Y, pos.Z);

        switch (i)
        {
            case 0:   // escudo
                StatusEffects.ApplyPlayer(StatusKind.Shield, 10f, 15.0, p);
                VisualFx.Burst(chest, new Color(90, 170, 255), 16, 3f, 2f, 0.12f, 0.6f);
                break;

            case 1:   // pulso EMP
                foreach (var e in Nearby(pos, 7.0, false))
                {
                    StatusEffects.Apply(e, StatusKind.Stun, 1f, 1.5, p);
                    StatusEffects.Apply(e, StatusKind.Slow, 0.5f, 4.0, p);
                    if (Factions.Of(e) == 3)   // las máquinas lo sufren de verdad
                    {
                        StatusEffects.Apply(e, StatusKind.Stun, 1f, 3.0, p);
                        hub.Send(e, new GameEvent(GameEvents.Melee, p, 4f));
                    }
                }
                VisualFx.Ring(pos, new Color(80, 255, 230), 7f, 32);
                VisualFx.Burst(chest, new Color(80, 255, 230), 14, 3.5f, 2f, 0.12f, 0.5f);
                AiNoise.Emit(canonical, 14f);
                break;

            case 2:   // empuje telequinético
                foreach (var e in Nearby(pos, 8.0, false).ToList())
                {
                    double ex = pos.X + _scale.DeltaX(pos.X, e.Position.X), dx = ex - pos.X, dz = e.Position.Z - pos.Z, d = Math.Sqrt(dx * dx + dz * dz);
                    if (d < 0.01) { dx = flat.X; dz = flat.Z; d = 1.0; }
                    if (dx / d * flat.X + dz / d * flat.Z < 0.3) continue;   // solo lo que tienes delante
                    hub.Send(e, new GameEvent(GameEvents.Melee, p, 2f));
                    if (!hub.Entities.Contains(e)) continue;
                    StatusEffects.Apply(e, StatusKind.Stun, 1f, 0.5, p);
                    var local = new Vec3d(ex, e.Position.Y, e.Position.Z);
                    float w = e.Def?.Width ?? 0.6f, h = e.Def?.Height ?? 1.8f;
                    for (int s = 0; s < 5; s++)   // 4 bloques de empujón, a pasos cortos para no atravesar paredes
                        local = VoxelPhysics.MoveAndCollide(_world, Blocks.Registry, local, new Vector3(w, h, w), new Vec3d(dx / d * 0.8, 0.0, dz / d * 0.8), out _);
                    _store.Move(e, local);
                }
                VisualFx.Ring(pos, new Color(200, 120, 255), 8f, 32);
                VisualFx.Burst(chest + new Vec3d(flat.X, 0, flat.Z), new Color(200, 120, 255), 14, 4f, 1.5f, 0.12f, 0.5f);
                AiNoise.Emit(canonical, 12f);
                break;

            case 3:   // curación psiónica
                p.Hp = MathF.Min(p.MaxHp, p.Hp + 8f);
                foreach (var e in Nearby(pos, 8.0, true))
                {
                    float max = e.GetFloat("max_hp");
                    e.Set("hp", MathF.Min(max, e.GetFloat("hp") + 8f));
                }
                VisualFx.Burst(chest, new Color(90, 255, 140), 18, 2.5f, 3f, 0.12f, 0.8f);
                break;

            case 4:   // salto mutante
                PlayerBody.PendingImpulse += new Vector3(flat.X * 14f, 9f, flat.Z * 14f);
                VisualFx.Burst(new Vec3d(pos.X, pos.Y + 0.1, pos.Z), new Color(255, 170, 70), 10, 3f, 1.5f, 0.12f, 0.5f);
                break;
        }
        hub.Notify($"{name}  (energia {p.Energy:0}/{p.MaxEnergy:0})");
    }
}
