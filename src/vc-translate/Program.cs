using System.Reflection;

var version = typeof(Program).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

if (args is ["--version"])
{
    Console.WriteLine(version);
    return 0;
}

Console.Error.WriteLine($"vc-translate {version}: commands are not implemented yet (VCST-6666, Phase 0 skeleton).");
return 1;
