using ReportGenerator.Web;

if (ScriptWorker.Wanted(args)) return ScriptWorker.Run(args);
if (EngineHost.Wanted(args)) return EngineHost.Run(() => ReportServer.Build(new WebApplicationOptions()));
if (ExternalRun.Wanted(args)) return ExternalRun.SaveToFile(args, () => ReportServer.Build(new WebApplicationOptions()), Console.Error);
ReportServer.Build(new WebApplicationOptions { Args = args }).Run();
return 0;
