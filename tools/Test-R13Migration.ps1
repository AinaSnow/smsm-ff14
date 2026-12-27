# Build both configuration classes together without touching plugin output or user settings.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root 'artifacts/r13-migration'
New-Item -ItemType Directory -Force -Path $dest | Out-Null
$old = git -C $root show 0d56406aa9582e90f9b33ff1b46bd3fbb597e3d5:src/SMSM.Dalamud/Configuration.cs
if ($LASTEXITCODE -ne 0) { throw 'Missing r12.7 Git object' }
$old -replace 'namespace SMSM.Dalamud;', 'namespace Previous;' | Set-Content "$dest/Previous.cs" -Encoding utf8
'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0-windows</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup><ItemGroup><Compile Include="../../src/SMSM.Dalamud/Configuration.cs"/><Reference Include="Dalamud"><HintPath>$(APPDATA)\XIVLauncher\addon\Hooks\dev\Dalamud.dll</HintPath></Reference></ItemGroup></Project>' | Set-Content "$dest/Migration.csproj" -Encoding utf8
@'
using SMSM.Dalamud;
int passed = 0, failed = 0;
void Check(bool ok, string name) { if (ok) passed++; else { failed++; Console.WriteLine("FAIL " + name); } }
foreach (var mode in new[] { "default", "performance", "portrait" })
{
    var old = new Previous.Configuration();
    if (mode == "default") old.ApplyDefaultPreset(); else if (mode == "performance") old.ApplyPerformancePreset(); else old.ApplyCinemaPortraitPreset();
    old.ColorTemp = -0.6f; old.Saturation = 1.24f; old.StudioFillColor = new(0.21f, 0.51f, 0.81f);
    var code = old.ExportShareCode();
    var now = new Configuration { ColorTemp = 0.6f, EnableZoneAutoPresets = true, EnableEnvAutoPresets = false, EnableHotkeys = true, PresetForDay = "local" };
    now.ZonePresets[77] = "test"; now.SavedPresets["test"] = "local";
    Check(now.TryImportShareCode(code, out var msg), mode + " import " + msg);
    Check(now.ColorTemp == old.ColorTemp && now.Saturation == old.Saturation, mode + " grade");
    Check(now.StudioFillColor == old.StudioFillColor, mode + " RGB");
    Check(now.EnableZoneAutoPresets && !now.EnableEnvAutoPresets && now.EnableHotkeys && now.PresetForDay == "local", mode + " preferences");
    Check(now.ZonePresets.GetValueOrDefault(77u) == "test" && now.SavedPresets.GetValueOrDefault("test") == "local", mode + " bindings");
    foreach (var bad in new[] { "", "SMSM1:!!!!", "SMSM1:YWJj" }) Check(!now.TryImportShareCode(bad, out _) && now.ColorTemp == old.ColorTemp, mode + " bad code");
    var before = now.ExportShareCode();
    foreach (var visual in new[] { 0f, 0.6f })
    {
        now.ColorTemp = visual;
        now.EnableZoneAutoPresets = false;
        var persisted = now.CreatePersistenceCopyWithVisualShareCode(before);
        Check(persisted.ColorTemp == old.ColorTemp && now.ColorTemp == visual, mode + " baseline at " + visual);
        Check(!persisted.EnableZoneAutoPresets && persisted.EnableHotkeys && persisted.PresetForDay == "local", mode + " persisted switches");
        persisted.ZonePresets[77] = "copy"; persisted.SavedPresets["test"] = "copy";
        Check(now.ZonePresets[77] == "test" && now.SavedPresets["test"] == "local", mode + " separate dictionaries");
        var reload = System.Text.Json.JsonSerializer.Deserialize<Configuration>(System.Text.Json.JsonSerializer.Serialize(persisted));
        Check(reload!.ColorTemp == old.ColorTemp && !reload.EnableZoneAutoPresets, mode + " scalar round trip");
    }
}
Console.WriteLine($"Migration {passed} passed {failed} failed");
return failed;
'@ | Set-Content "$dest/Program.cs" -Encoding utf8
dotnet run --project "$dest/Migration.csproj" -c Release
if ($LASTEXITCODE -ne 0) { throw 'Migration checks failed' }
