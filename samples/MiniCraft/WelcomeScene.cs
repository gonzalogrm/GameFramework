using GF.UI;
using Microsoft.Xna.Framework;
using Myra.Graphics2D.UI;

namespace MiniCraft;

/// <summary>Pantalla de bienvenida al empezar una partida nueva: dónde estás, de qué país y cómo está el mundo. Esc o "Comenzar" la cierran.</summary>
public sealed class WelcomeScene : UiScene
{
    private readonly City _city;
    private readonly Realm? _realm;
    private readonly WorldLore _lore;

    public WelcomeScene(City city, Realm? realm, WorldLore lore)
    {
        _city = city; _realm = realm; _lore = lore;
    }

    public override bool IsOverlay => true;

    protected override Widget BuildUi()
    {
        var panel = new VerticalStackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Widgets.Add(Ui.Title($"Bienvenido a {CityNames.Title(_city)}"));

        if (_realm != null)
        {
            panel.Widgets.Add(Line($"{_realm.Name}\n{_realm.RulerTitle} {_realm.Ruler} gobierna estas tierras desde {_realm.CapitalName}.\nCarácter: {_realm.Ethos.Dominant}."));
            var enemies = _lore.Realms.Where(o => o.Id != _realm.Id && _lore.Between(_realm, o) == Relation.War).Select(o => o.ShortName).ToList();
            var allies = _lore.Realms.Where(o => o.Id != _realm.Id && _lore.Between(_realm, o) == Relation.Allied).Select(o => o.ShortName).ToList();
            if (enemies.Count > 0) panel.Widgets.Add(Line("En guerra con: " + string.Join(", ", enemies)));
            if (allies.Count > 0) panel.Widgets.Add(Line("Aliados: " + string.Join(", ", allies)));
            panel.Widgets.Add(Line($"El mundo se reparte entre {_lore.Realms.Count} países y {_lore.Factions.Count} facciones (H para consultarlos)."));
        }
        else panel.Widgets.Add(Line("Estas son tierras sin ley: ningún país las reclama."));

        panel.Widgets.Add(Line("Habla con los aldeanos (T) para saber qué necesita la ciudad.\nE inventario | M mapa | H historia | U universo | F3 depuración"));
        panel.Widgets.Add(Ui.Button("Comenzar", () => Game.Scenes.Pop(), 220));
        return Ui.Dim(panel);
    }

    private static Label Line(string text) => new() { Text = text, HorizontalAlignment = HorizontalAlignment.Center };

    public override void Load()
    {
        base.Load();
        Game.Input.SetMouseCaptured(false);
    }

    public override void Update(GameTime gameTime)
    {
        if (Game.Input.Pressed("Pause")) Game.Scenes.Pop();
    }
}
