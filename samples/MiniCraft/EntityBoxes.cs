using GF.Core;
using GF.World;
using GF.World.Entities;
using GF.World.Voxel;
using GF.World.Map;
using Microsoft.Xna.Framework;

namespace MiniCraft;

/// <summary>Las entidades activas listas para dibujar, con el color de su tipo atenuado por la luz de su celda y una pose según lo que estén haciendo.</summary>
public static class EntityBoxes
{
    private static float Brightness(float level) => MathF.Max(0.08f, MathF.Pow(0.82f, 15f - level));

    public static IEnumerable<EntityBox> Build(EntityStore entities, WorldScale scale, Vec3d playerPos, VoxelWorldRenderer renderer,
        World<ushort> world, Vector3 skyLight)
    {
        double now = AiNoise.Now;
        foreach (var e in entities.Active)
        {
            var def = EntityTypes.Registry.Get(e.TypeId);
            var color = new Color(def.R, def.G, def.B);
            // La luz de su celda (las entidades son canónicas: X relativa al jugador): de noche y en cuevas se oscurecen.
            double x = playerPos.X + scale.DeltaX(playerPos.X, e.Position.X);
            var cell = new CellCoord(IntMath.FloorToInt(x), IntMath.FloorToInt(e.Position.Y + 0.5), IntMath.FloorToInt(e.Position.Z));
            // Sin el terreno de su chunk construido y ya visible, la entidad flotaría sobre el vacío (aparecía y desaparecía a lejos).
            if (!renderer.IsFullyVisible(world.Shape.ToChunk(cell))) continue;
            var lv = renderer.Light.Sample(cell);
            // Sin dato de luz todavía se supone cielo abierto (de noche, oscuro): antes se dibujaba a pleno brillo.
            var t = lv.Known ? lv.Total : Vector3.Max(lv.Ambient, skyLight * LightField.Max);
            color = new Color(color.ToVector3() * new Vector3(Brightness(t.X), Brightness(t.Y), Brightness(t.Z)));

            // ---- Pose: se agacha al preparar un golpe, se estira al golpear, culebrea al lanzar una habilidad, tiembla si está aturdido y parpadea al ser herido.
            float lean = 0f, sx = 1f, sy = 1f, hop = 0f;
            if (e.Data is NpcSystem.NpcState ns)
            {
                var m = ns.Mind;
                if (m.AttackPhase == 1)
                {
                    var atk = AttackCatalog.For(e);
                    float p = atk.Windup > 0f ? Math.Clamp(1f - m.WindTimer / atk.Windup, 0f, 1f) : 1f;
                    sy = 1f - 0.2f * p;
                    sx = 1f + 0.15f * p;
                    color = Color.Lerp(color, new Color(255, 40, 30), 0.65f);   // se tiñe de rojo
                }
                else if (m.AttackPhase == 2)
                {
                    float s = MathF.Sin((float)now * 14f);
                    hop = 0.12f + 0.06f * s;
                    sy = 1f + 0.08f * s;
                    color = Color.Lerp(color, new Color(60, 200, 255), 0.6f);   // preparando una habilidad
                }
                double age = now - m.StrikeAt;
                if (age >= 0.0 && age < 0.2)   // acaba de golpear o disparar
                {
                    float k = 1f - (float)(age / 0.2);
                    sy *= 1f + 0.25f * k;
                    sx *= 1f - 0.12f * k;
                    lean += 0.1f * k;
                }
                double hurtAge = now - m.HurtAt;
                if (hurtAge >= 0.0 && hurtAge < 0.15)   // flash blanco al recibir daño
                {
                    color = Color.Lerp(color, Color.White, 0.7f * (1f - (float)(hurtAge / 0.15)));
                    lean += MathF.Sin((float)now * 60f) * 0.05f;
                }
                float speed = MathF.Sqrt(ns.Vel.X * ns.Vel.X + ns.Vel.Z * ns.Vel.Z);
                if (speed > 0.5f && ns.OnGround) hop += 0.06f * MathF.Abs(MathF.Sin((float)now * (6f + speed) + (e.Id & 7)));   // rebote al andar
            }
            if (StatusEffects.Has(e, StatusKind.Stun)) lean += MathF.Sin((float)now * 35f) * 0.07f;

            if (Mutations.Of(e) != Mutation.None) color = Color.Lerp(color, new Color(120, 230, 90), 0.2f);   // mutado: tinte verdoso
            color = StatusEffects.Tint(e, color);   // aturdida, ardiendo, envenenada, aterrada o con escudo
            yield return new EntityBox(e.Position, new Vector3(def.Width, def.Height, def.Width), color, lean, sx, sy, hop);
        }
    }
}
