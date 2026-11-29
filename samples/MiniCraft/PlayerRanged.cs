using GF.Core;
using GF.Engine;
using GF.World.Entities;
using GF.World.Events;
using GF.World.Items;
using GF.World.Map;
using Microsoft.Xna.Framework;

namespace MiniCraft;

/// <summary>
/// Ataque a distancia del jugador (tecla R, "Shoot"). Dispara el arma que lleve EQUIPADA en la mano si tiene la propiedad "ranged" (items.json):
///   ranged         tipo de proyectil: arrow, plasma, bullet, dart.
///   ammo           objeto que consume (uno por disparo).
///   charge         segundos de tensado (0 = dispara al pulsar; con tensado, mantén R y suelta: el daño y la velocidad crecen con la carga).
///   cooldown       segundos entre disparos.   ranged_damage   daño con la carga completa.   spread   dispersión.
/// El proyectil sale de los ojos hacia donde mira la cámara, hace ruido (lo oyen los enemigos) y daña a la primera entidad que toca.
/// </summary>
internal sealed class PlayerRanged
{
    private readonly WorldScale _scale;
    private readonly Random _rng = new(8128);
    private float _charge, _cooldown;
    private bool _wasDown, _fullNotified;

    public PlayerRanged(WorldScale scale) => _scale = scale;

    private static ItemDef? EquippedRanged(PlayerState player)
    {
        int slot = player.Equipment.FindSlot("hand");
        if (slot < 0 || player.Equipment.Get(slot) is not { } id) return null;
        var def = ItemTypes.Registry.Get(id);
        return def.Get("ranged") is { Kind: PropKind.Text } ? def : null;
    }

    private static float F(ItemDef def, string name, float fallback) => def.Get(name)?.AsFloat ?? fallback;

    private static ProjectileType TypeOf(string name) => name switch
    {
        "arrow" => ProjectileType.Arrow,
        "plasma" => ProjectileType.Plasma,
        "dart" => ProjectileType.Dart,
        _ => ProjectileType.Bullet,
    };

    public void Update(InputService input, float dt, FirstPersonCamera cam, ProjectileSystem shots, PlayerState player, EventHub hub)
    {
        _cooldown -= dt;
        bool down = input.IsDown("Shoot") && input.MouseCaptured;
        var weapon = EquippedRanged(player);
        if (weapon == null || player.Hp <= 0f) { _charge = 0f; _fullNotified = false; _wasDown = down; return; }

        float chargeTime = F(weapon, "charge", 0f);
        if (chargeTime <= 0f)
        {
            if (down && !_wasDown && _cooldown <= 0f) Fire(weapon, 1f, cam, shots, player, hub);
        }
        else
        {
            if (down)
            {
                _charge = MathF.Min(chargeTime, _charge + dt);
                if (_charge >= chargeTime && !_fullNotified) { _fullNotified = true; hub.Notify("Arco tenso"); }
            }
            else if (_wasDown && _charge > 0.15f && _cooldown <= 0f) Fire(weapon, _charge / chargeTime, cam, shots, player, hub);
            if (!down) { _charge = 0f; _fullNotified = false; }
        }
        _wasDown = down;
    }

    private void Fire(ItemDef weapon, float power, FirstPersonCamera cam, ProjectileSystem shots, PlayerState player, EventHub hub)
    {
        var defs = ItemTypes.Registry;
        string ammo = weapon.Get("ammo")?.AsText ?? "";
        if (!defs.TryGetId(ammo, out ushort ammoId) || player.Inventory.CountOf(ammoId) <= 0)
        {
            hub.Notify($"Sin municion para {weapon.Title}");
            _cooldown = 0.5f;
            return;
        }
        player.Inventory.Remove(ammoId, 1);

        var dir = cam.Forward;
        float spread = F(weapon, "spread", 0.02f) * (1.3f - 0.5f * power);
        dir += new Vector3((float)(_rng.NextDouble() - 0.5) * spread, (float)(_rng.NextDouble() - 0.5) * spread, (float)(_rng.NextDouble() - 0.5) * spread);
        var eye = cam.Position;
        var origin = eye.Add(dir * 0.6f - new Vector3(0f, 0.12f, 0f));
        float damage = F(weapon, "ranged_damage", 4f) * (0.4f + 0.6f * power);
        var type = TypeOf(weapon.Get("ranged")?.AsText ?? "");

        shots.FireFriendly(origin, dir, type, damage, player, 0.55f + 0.45f * power);
        AiNoise.Emit(new Vec3d(_scale.WrapX(eye.X), eye.Y, eye.Z), type == ProjectileType.Arrow ? 10f : 22f);   // el disparo se oye
        _cooldown = F(weapon, "cooldown", 0.4f);
    }
}
