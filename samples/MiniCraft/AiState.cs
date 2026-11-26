namespace MiniCraft;

/// <summary>
/// Estados de la IA de las entidades. Los de combate se irán usando en los parches siguientes; aquí ya están declarados para no tener que tocar el enum después.
/// </summary>
public enum AiState
{
    // Calma
    Idle, Wander, Rest, Graze, Bored, Curious, Social, Sleep, Return, Patrol, Follow,
    // Alerta y miedo
    Alert, Flee, Fear,
    // Combate (parches 40+)
    Stalk, Chase, Attack, Search, Retreat, Ranged, Cast, Stunned,
}

public static class AiStates
{
    public static string Title(AiState s) => s switch
    {
        AiState.Idle => "parado",
        AiState.Wander => "paseando",
        AiState.Rest => "descansando",
        AiState.Graze => "pastando",
        AiState.Bored => "aburrido",
        AiState.Curious => "curioso",
        AiState.Social => "conversando",
        AiState.Sleep => "durmiendo",
        AiState.Return => "volviendo",
        AiState.Patrol => "patrullando",
        AiState.Follow => "siguiendo",
        AiState.Alert => "alerta",
        AiState.Flee => "huyendo",
        AiState.Fear => "con miedo",
        AiState.Stalk => "acechando",
        AiState.Chase => "persiguiendo",
        AiState.Attack => "atacando",
        AiState.Search => "buscando",
        AiState.Retreat => "retirandose",
        AiState.Ranged => "disparando",
        AiState.Cast => "usando habilidad",
        AiState.Stunned => "aturdido",
        _ => s.ToString(),
    };
}
