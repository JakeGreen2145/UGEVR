using System;
using System.IO;
using System.Security.Cryptography;
using UGEVR.Controller;
using static UGEVR.Controller.OpenXRBindingScope;

if (args.Length != 2 || Directory.Exists(args[0])) throw new ArgumentException("Expected fresh profile root and controller digest");
var assembly = typeof(OpenXRBindingStore).Assembly.Location;
if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly))) != args[1])
    throw new InvalidDataException("Unexpected controller assembly");
const string game = "steam:1001", peer = "steam:1002";
OpenXRBindingStore Open(string id) => new(new ProfileStore(args[0], id));
void Expect(string id, string masks, OpenXRBindingScope source)
{
    var store = Open(id);
    if (store.Resolve(OpenXRProfile.Touch).Source != source || store.Resolve(OpenXRProfile.Index).Source != source ||
        store.CreateLaunchArgument(id) != $"-ugevrActionBindings=v1/{id}/{masks}")
        throw new InvalidDataException("Unexpected profile for " + id);
}
Expect(game, "0/0", BuiltIn);
var selected = Open(game);
selected.Save(OpenXRProfile.Touch, Personal, OpenXRHand.Left, new("y/click", true));
selected.Save(OpenXRProfile.Index, Personal, OpenXRHand.Right, new("b/click", true));
Expect(game, "5/a", Personal);
Expect(peer, "0/0", BuiltIn);
try {
    selected.CreateLaunchArgument(peer);
    throw new InvalidDataException("Accepted the wrong game");
} catch (ArgumentException) { }
Console.WriteLine(Open(game).CreateLaunchArgument(game));
