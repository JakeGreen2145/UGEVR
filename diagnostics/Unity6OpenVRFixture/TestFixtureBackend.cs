using System;

public static class TestFixtureBackend
{
    public static void Run()
    {
        Check(true, true, false, true);
        Check(false, false, true, true);
        Check(true, false, true, false);
        Check(false, true, false, false);
        foreach (var il2cpp in new[] { false, true })
        {
            Check(il2cpp, false, false, false);
            Check(il2cpp, true, true, false);
        }
    }

    static void Check(bool il2cpp, bool gameAssembly, bool mono, bool expected)
    {
        if (FixtureBackend.Matches(il2cpp, gameAssembly, mono) != expected)
            throw new InvalidOperationException("Wrong fixture backend decision");
    }
}
