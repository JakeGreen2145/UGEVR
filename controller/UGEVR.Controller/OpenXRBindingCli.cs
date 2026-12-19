using System.Globalization;

namespace UGEVR.Controller;

internal static class OpenXRBindingCli
{
    internal const string Usage =
        "UGEVR openxr-bindings show|set|reset-hand|remove --storage-root PATH --game-id ID --scope global|personal --profile touch|index\n" +
        "  set and reset-hand require --hand left|right. set also requires --primary COMPONENT --swap-trigger-squeeze true|false.\n" +
        "  Touch left uses x/click or y/click. Other hands use a/click or b/click. remove deletes both hands at the selected scope. Offline only.";

    internal static int Run(string[] args)
    {
        if (args is [] or ["--help"] or ["help"]) { Console.WriteLine(Usage); return 0; }
        var operation = args[0];
        if (operation is not ("show" or "set" or "reset-hand" or "remove"))
            throw new ArgumentException(Usage);
        var options = new Options(args[1..]);
        List<string> keys = ["storage-root", "game-id", "scope", "profile"];
        if (operation is "set" or "reset-hand") keys.Add("hand");
        if (operation == "set") keys.AddRange(["primary", "swap-trigger-squeeze"]);
        options.Allow(keys.ToArray());
        var scope = options.Required("scope") switch
        {
            "personal" => OpenXRBindingScope.Personal,
            "global" => OpenXRBindingScope.Global,
            _ => throw new ArgumentException("Use --scope personal or global.")
        };
        var profile = options.Required("profile") switch
        {
            "touch" => OpenXRProfile.Touch,
            "index" => OpenXRProfile.Index,
            _ => throw new ArgumentException("Use --profile touch or index.")
        };
        var game = new ProfileStore(options.Required("storage-root"), options.Required("game-id"));
        var store = new OpenXRBindingStore(game);
        var output = new Dictionary<string, string> {
            ["schema_version"] = "1", ["operation"] = operation, ["game_id"] = game.GameId,
            ["profile"] = options.Required("profile"), ["scope"] = options.Required("scope"),
            ["runtime_applied"] = "false"
        };
        if (operation == "remove")
        {
            // A malformed lower layer must not turn a completed deletion into a reported failure.
            output["removed"] = store.Reset(profile, scope) ? "true" : "false";
        }
        else
        {
            OpenXRProfileBindings result;
            if (operation == "show") result = store.Resolve(profile, scope);
            else
            {
                var hand = options.Required("hand") switch
                {
                    "left" => OpenXRHand.Left,
                    "right" => OpenXRHand.Right,
                    _ => throw new ArgumentException("Use --hand left or right.")
                };
                result = operation == "reset-hand" ? store.ResetHand(profile, scope, hand) :
                    store.Save(profile, scope, hand, new(options.Required("primary"), options.Boolean("swap-trigger-squeeze")));
            }
            output["source"] = result.Source == OpenXRBindingScope.BuiltIn ? "built-in" : result.Source.ToString().ToLowerInvariant();
            output["native_flags"] = result.NativeFlags.ToString("x1", CultureInfo.InvariantCulture);
            output["left_primary"] = result.Left.Primary;
            output["left_swap_trigger_squeeze"] = result.Left.SwapTriggerAndSqueeze ? "true" : "false";
            output["right_primary"] = result.Right.Primary;
            output["right_swap_trigger_squeeze"] = result.Right.SwapTriggerAndSqueeze ? "true" : "false";
        }
        FlatYaml.Print(output);
        return 0;
    }
}
