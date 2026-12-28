namespace UGEVR.Controller;

internal static partial class Program
{
    static bool IsLiveOperation(string? action) => action is "inspect" or "attachment-save" or "attachment-reload" or
        "attachment-detach" or "lua-load" or "lua-reload" or "lua-disable" or "lua-status" || IsAgentOperation(action);

    static bool IsAgentOperation(string? action) => action is
        "context-snapshot" or "scene-query" or "capture-eyes" or "record-start" or "record-stop" or
        "editor-pin" or "editor-unpin" or "editor-clear-pins" or
        "editor-enable" or "editor-disable" or "editor-status" or "editor-cancel" or
        "editor-world" or "editor-left" or "editor-right" or "editor-head" or
        "editor-translate" or "editor-rotate" or "editor-scale";

    static Task<int> LiveAuthoring(string[] args)
    {
        if (args.Length == 0 || !IsLiveOperation(args[0]))
            throw new ArgumentException("Use a live authoring, attachment or Lua operation. Run help.");
        var operation = args[0];
        var options = new Options(args[1..]);
        options.Allow("session-dir", "expected-run-id", "approved-sha256", "timeout-seconds", "expected-command-revision");
        var approval = options.Has("approved-sha256") ? options.Required("approved-sha256") : null;
        if (operation is "lua-load" or "lua-reload" ? (approval == null || !ProfileStore.ValidHash(approval)) : approval != null)
            throw new ArgumentException("Lua load and reload require the reviewed lowercase --approved-sha256.");
        string[] guard = options.Has("expected-command-revision")
            ? ["--expected-command-revision", options.Required("expected-command-revision")] : [];
        var command = new Options(["--session-dir", DirectoryPath(options), "--expected-run-id",
            options.Required("expected-run-id"), .. guard, "--timeout-seconds",
            options.Has("timeout-seconds") ? options.Required("timeout-seconds") : "30"]);
        return Command(command, true, null, extension: operation, approval: approval);
    }
}
