// Configuration.cs needs only the version contract. Keep the offline runner independent of the game host.
namespace Dalamud.Configuration;

public interface IPluginConfiguration
{
    int Version { get; set; }
}
