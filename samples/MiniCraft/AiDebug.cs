using GF.World.Events;

namespace MiniCraft;

/// <summary>Depuración de la IA (tecla F4): VisualFx dibuja estados, líneas de visión, caminos A*, destinos, ruidos y atascos mientras esté activa.</summary>
public static class AiDebug
{
    public static bool Enabled { get; private set; }

    public static void Toggle(EventHub hub)
    {
        Enabled = !Enabled;
        if (!Enabled) { hub.Notify("Depuracion IA desactivada"); return; }

        hub.Notify("Depuracion IA: rombo = estado (verde calma, amarillo alerta, rojo combate, cian habilidad, violeta busca, naranja huye, azul social, gris duerme) | " +
                   "linea verde/roja = ve/no ve al jugador | azul = camino A* | circulo = ruido | X roja = atascado");
        var counts = hub.Entities.Active
            .Select(e => (e.Data as NpcSystem.NpcState)?.Mind)
            .Where(m => m != null && m.Ready)
            .GroupBy(m => m!.State)
            .OrderByDescending(g => g.Count())
            .Select(g => $"{AiStates.Title(g.Key)} {g.Count()}");
        Console.WriteLine("[ai] estados de las entidades activas: " + string.Join(", ", counts));
    }
}
