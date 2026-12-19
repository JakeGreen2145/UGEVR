using System;
using System.Globalization;

namespace Ugevr
{
    // Frozen for this player. The expected identity comes from the installation,
    // independently of the profile store that supplied the launch argument.
    internal sealed class OpenXRActionSelection
    {
        const string Option = "-ugevrActionBindings";
        internal readonly string GameId;
        internal readonly uint Touch, Index;

        OpenXRActionSelection(string gameId, uint touch, uint index)
        {
            GameId = gameId;
            Touch = touch;
            Index = index;
        }

        static bool Canonical(string game)
        {
            uint app;
            if (game.StartsWith("steam:", StringComparison.Ordinal))
                return uint.TryParse(game.Substring(6), NumberStyles.None, CultureInfo.InvariantCulture, out app) &&
                    app > 0 && game == "steam:" + app.ToString(CultureInfo.InvariantCulture);
            if (game.Length != 45 || !game.StartsWith("assigned:", StringComparison.Ordinal)) return false;
            try {
                var id = new Guid(game.Substring(9));
                return id != Guid.Empty && game == "assigned:" + id.ToString("D");
            } catch (FormatException) { return false; }
        }

        static uint Mask(string value)
        {
            int digit = value.Length == 1 ? "0123456789abcdef".IndexOf(value[0]) : -1;
            if (digit < 0) throw new InvalidOperationException("Expected one lowercase binding digit per profile");
            return (uint)digit;
        }

        internal static OpenXRActionSelection Parse(string[] args, bool paired, Func<string> expectedGame)
        {
            OpenXRActionSelection result = null;
            foreach (string arg in args) {
                if (!arg.StartsWith(Option, StringComparison.OrdinalIgnoreCase)) continue;
                string[] fields = arg.Split('/');
                if (!paired || result != null || fields.Length != 4 || fields[0] != Option + "=v1" ||
                    !Canonical(fields[1]) || fields[1] != expectedGame())
                    throw new InvalidOperationException("Expected one paired action binding for the configured game");
                result = new OpenXRActionSelection(fields[1], Mask(fields[2]), Mask(fields[3]));
            }
            return result;
        }
    }
}
