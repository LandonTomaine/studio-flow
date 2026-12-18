using StudioFlow.Web;

if (OperatingSystem.IsWindows() && Path.GetFileName(Environment.ProcessPath) == "Studio Flow.exe")
{
    return await Desktop.Run(args is ["--background"]);
}

if (OperatingSystem.IsWindows() && args is ["--from-source"] or ["--from-source", "--background"])
{
    return await Desktop.Run(args.Length == 2, source: true);
}

if (OperatingSystem.IsWindows() && args is ["--reopen-source"] or ["--reopen-source", "--background"])
{
    return await Desktop.Run(args.Length == 2, source: true, reopenOnly: true);
}

await LocalWeb.Build(args).RunAsync();
return 0;
