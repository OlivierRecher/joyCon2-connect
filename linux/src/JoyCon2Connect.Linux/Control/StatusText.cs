using System.Text;
using JoyCon2.Core;
using JoyCon2Connect.Linux.Bluetooth;
using JoyCon2Connect.Linux.Services;

namespace JoyCon2Connect.Linux.Control;

/// <summary>Text shown by « joycon2-connect status », and the « 2g » / « 2d » controller selectors.</summary>
public static class StatusText
{
    public static string Format(IReadOnlyList<PlayerSnapshot> players, string bluetooth, string? adapter,
        string pad, string dsu)
    {
        var o = new StringBuilder();
        o.AppendLine($"Bluetooth         : {bluetooth}{(adapter is null ? "" : $" (adaptateur {adapter})")}");
        o.AppendLine($"Manette virtuelle : {pad}");
        o.AppendLine($"Serveur DSU       : {dsu}");
        o.AppendLine();
        if (players.Count == 0)
        {
            o.AppendLine("Aucune manette. Maintenez le bouton SYNC de la manette jusqu'au défilement des voyants ;");
            o.AppendLine("une manette déjà associée à ce PC se reconnecte d'un appui sur n'importe quel bouton.");
            return o.ToString();
        }
        foreach (var p in players)
        {
            o.AppendLine($"Joueur {p.Index + 1} — {LayoutName(p)}{(p.HasPad ? "" : " (sans manette virtuelle)")}");
            foreach (var m in p.Members)
            {
                string id = Selector(p, m).PadRight(4);
                string state = m.Connected
                    ? $"batterie {m.Battery} %{(m.Charging ? " (en charge)" : "")}, {m.ReportRate:0} rapports/s"
                      + (m.MouseMode ? ", mode souris" : "") + (m.FactoryCalibrated ? "" : ", calibration apprise")
                    : $"déconnectée — retour possible pendant {Remaining(m.LostForMs)}";
                o.AppendLine($"  {id}{m.Model.DisplayName(),-16} {BlueZValues.FormatAddress(m.Address)}  {state}");
            }
        }
        return o.ToString();
    }

    public static string LayoutName(PlayerSnapshot p) => p.Layout switch
    {
        PadLayout.Dual => "paire de Joy-Con 2",
        PadLayout.SingleLeft => "Joy-Con 2 (G) à l'horizontale",
        PadLayout.SingleRight => "Joy-Con 2 (D) à l'horizontale",
        _ => p.Members.FirstOrDefault()?.Model.DisplayName() ?? "manette",
    };

    /// <summary>« 2 » for a player with one controller, « 2g » / « 2d » inside a Joy-Con pair.</summary>
    public static string Selector(PlayerSnapshot p, MemberSnapshot m) =>
        p.Members.Count == 1 ? $"{p.Index + 1}" : $"{p.Index + 1}{(m.Model == ControllerModel.JoyConLeft ? "g" : "d")}";

    private static string Remaining(long? lostForMs)
    {
        long left = Math.Max(0, ControllerHub.ReturnWindowMs - (lostForMs ?? 0)) / 1000;
        return left >= 60 ? $"{left / 60} min {left % 60:00} s" : $"{left} s";
    }

    /// <summary>Resolves « 2 », « 2g », « 2d » or a Bluetooth address to a controller address.</summary>
    public static (ulong? Address, string? Error) ResolveMember(IReadOnlyList<PlayerSnapshot> players, string selector)
    {
        selector = selector.Trim();
        if (selector.Contains(':'))
        {
            var hex = selector.Replace(":", "");
            if (ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var mac)
                && players.SelectMany(p => p.Members).Any(m => m.Address == mac))
                return (mac, null);
            return (null, $"aucune manette {selector}");
        }
        char side = char.ToLowerInvariant(selector[^1]);
        bool hasSide = side is 'g' or 'd' or 'l' or 'r';
        if (!int.TryParse(hasSide ? selector[..^1] : selector, out int number))
            return (null, $"« {selector} » : attendu un numéro de joueur (2), un Joy-Con (2g, 2d) ou une adresse");
        var player = players.FirstOrDefault(p => p.Index == number - 1);
        if (player is null) return (null, $"aucun joueur {number}");
        if (!hasSide)
        {
            if (player.Members.Count == 1) return (player.Members[0].Address, null);
            return (null, $"le joueur {number} a deux Joy-Con : précisez {number}g ou {number}d");
        }
        var model = side is 'g' or 'l' ? ControllerModel.JoyConLeft : ControllerModel.JoyConRight;
        var member = player.Members.FirstOrDefault(m => m.Model == model);
        return member is null ? (null, $"pas de {model.DisplayName()} chez le joueur {number}") : (member.Address, null);
    }

    public static (int? Index, string? Error) ResolvePlayer(IReadOnlyList<PlayerSnapshot> players, string text)
    {
        if (!int.TryParse(text.Trim(), out int number)) return (null, $"« {text} » n'est pas un numéro de joueur");
        return players.Any(p => p.Index == number - 1) ? (number - 1, null) : (null, $"aucun joueur {number}");
    }
}
