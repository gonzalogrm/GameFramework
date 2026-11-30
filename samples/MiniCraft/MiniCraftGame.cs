using GF.Engine;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace MiniCraft;

public sealed class MiniCraftGame : FrameworkGame
{
    /// <summary>La partida en marcha (para sistemas que necesitan leer el input sin pasar por la escena).</summary>
    public static MiniCraftGame? Instance { get; private set; }

    /// <summary>Color del cielo en el horizonte (fondo y niebla): lo actualiza el ciclo día/noche cada frame.</summary>
    public static Color SkyColor { get; set; } = new(135, 180, 235);
    protected override Color ClearColor => SkyColor;

    protected override void Initialize()
    {
        Instance = this;
        Window.Title = "MiniCraft (GameFramework demo)";
        Input.Bind("Forward", Keys.W, Keys.Up);
        Input.Bind("Back", Keys.S, Keys.Down);
        Input.Bind("Left", Keys.A, Keys.Left);
        Input.Bind("Right", Keys.D, Keys.Right);
        Input.Bind("Jump", Keys.Space);
        Input.Bind("Sprint", Keys.LeftShift);
        Input.Bind("Pause", Keys.Escape);
        Input.Bind("Map", Keys.M);
        Input.Bind("Fly", Keys.F);                          // activar / desactivar el vuelo
        Input.Bind("AutoStep", Keys.G);                     // activar / desactivar el escalón automático
        Input.Bind("Descend", Keys.LeftControl, Keys.C);    // bajar mientras vuelas
        Input.Bind("Talk", Keys.T);                         // emitir un evento de conversación al objetivo
        Input.Bind("Fireball", Keys.B);                     // emitir una bola de fuego sobre el objetivo
        Input.Bind("Night", Keys.N);                        // velocidad del ciclo día/noche: normal, rápido, parado
        Input.Bind("History", Keys.H);                    // historia del mundo y objetos legendarios (depuracion)
        Input.Bind("Universe", Keys.U);                    // mapa del universo: galaxias, sistemas solares y planetas
        Input.Bind("Inventory", Keys.E);                   // inventario y equipamiento
        Input.Bind("Inspect", Keys.I);                      // panel de propiedades del bloque o la entidad apuntados
        Input.Bind("Grenade", Keys.V);                      // lanzar la granada seleccionada
        Input.Bind("GrenadeType", Keys.X);                  // cambiar de granada: humo, toxica, esporas
        Input.Bind("Skill1", Keys.Z);                       // habilidades del jugador: escudo, pulso EMP, empuje, curacion, salto
        Input.Bind("Skill2", Keys.Q);
        Input.Bind("Skill3", Keys.J);
        Input.Bind("Skill4", Keys.K);
        Input.Bind("Skill5", Keys.L);
        Input.Bind("AiDebug", Keys.F4);                     // depuración de la IA: estados, visión, caminos, ruidos y atascos
        Input.Bind("Shoot", Keys.R);                        // disparar el arma a distancia equipada (el arco se tensa mientras se mantiene)

        // Objetos (items.json) y después los tipos de entidad (entitytypes.json: prototipos, inventarios y variantes, que los referencian),
        // antes de crear ninguna escena.
        foreach (var message in ItemTypes.Load(ItemTypes.DefaultPath)) Console.Error.WriteLine("[items] " + message);
        foreach (var message in EntityTypes.Load(EntityTypes.DefaultPath, ItemTypes.Registry)) Console.Error.WriteLine("[entitytypes] " + message);

        // IA de combate (ataques, habilidades, facciones, mutaciones, proyectiles): ai.json; si falta se usan los valores por defecto del codigo.
        foreach (var message in AiData.Load(AiData.DefaultPath)) Console.Error.WriteLine("[ai] " + message);

        base.Initialize();
        Scenes.Push(new MainMenuScene());
    }
}
