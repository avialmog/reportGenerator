using ReportGenerator.Web;

if (ScriptWorker.Wanted(args)) return ScriptWorker.Run(args);
ReportServer.Build(new WebApplicationOptions { Args = args }).Run();
return 0;
