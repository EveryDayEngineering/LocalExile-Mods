using GameServer.Modding;

public sealed class Greeting : IMod
{
    public void Load(IModContext mod)
    {
        mod.Log($"Hello from {mod.Manifest.Id} {mod.Manifest.Version}!");
    }
}
