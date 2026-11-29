using GF.Core;
using GF.World.Entities;
using GF.World.Map;

namespace MiniCraft;

/// <summary>Sigilo: multiplicador de daño de los ataques furtivos del jugador.</summary>
public static class Stealth
{
    /// <summary>
    /// Multiplicador del daño de un ataque del jugador a 'e'. Si el objetivo no te ha detectado (paseando, parado, durmiendo, buscando...) y atacas agachado o
    /// por la espalda (se aleja de ti), el ataque es FURTIVO: x3 (x4 si duerme). Coordenadas locales al jugador.
    /// </summary>
    public static float Multiplier(Entity e, Vec3d player, out bool sneak)
    {
        sneak = false;
        if (e.Data is not NpcSystem.NpcState ns || !ns.Mind.Ready) return 1f;
        var state = ns.Mind.State;
        if (state == AiState.Sleep) { sneak = true; return 4f; }

        bool unaware = state is AiState.Patrol or AiState.Idle or AiState.Wander or AiState.Rest or AiState.Graze or AiState.Bored or AiState.Search or AiState.Return;
        if (!unaware) return 1f;

        // ¿Va de espaldas a ti? Las entidades no tienen "frente": se toma el sentido de su marcha.
        double sx = ns.Vel.X, sz = ns.Vel.Z, speed = Math.Sqrt(sx * sx + sz * sz);
        bool movingAway = false;
        if (speed > 0.3)
        {
            double tx = player.X - e.Position.X, tz = player.Z - e.Position.Z, td = Math.Sqrt(tx * tx + tz * tz);
            movingAway = td > 0.01 && (sx / speed) * (tx / td) + (sz / speed) * (tz / td) < -0.2;
        }
        if (!PlayerBody.IsCrouching && !movingAway) return 1f;
        sneak = true;
        return 3f;
    }
}

/// <summary>Los pasos del jugador hacen ruido que solo oyen los ENEMIGOS (facción -1): andando a 6 bloques, corriendo a 16, agachado nada.</summary>
internal sealed class PlayerStealth
{
    private readonly WorldScale _scale;
    private float _timer;

    public PlayerStealth(WorldScale scale) => _scale = scale;

    public void Update(float dt)
    {
        if (PlayerBody.MoveSpeed < 0.5f || PlayerBody.IsCrouching) { _timer = 0.3f; return; }
        if ((_timer -= dt) > 0f) return;
        _timer = PlayerBody.IsSprinting ? 0.35f : 0.6f;
        var p = PlayerBody.LastPosition;
        AiNoise.Emit(new Vec3d(_scale.WrapX(p.X), p.Y, p.Z), PlayerBody.IsSprinting ? 16f : 6f, -1, -1);
    }
}
