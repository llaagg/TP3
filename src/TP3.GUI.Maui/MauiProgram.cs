

namespace TP3.GUI.Maui;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{

		var bootFilePath = Path.Combine(FileSystem.AppDataDirectory, "config", "boot.tp3");
		var available = new List<(string Name, bool Enabled)>
		{
			("filesystem", true), ("database", true), ("llm", true), ("remotes", true),
			("attached", true), ("webdav", true), ("ipc", false), ("personal-system", true),
			("init-service", true), ("pgp", true), ("name-spaces", true)
		};
#if ANDROID
		available.Add(("mobile", true));
#endif
		var boot = BootServices.Load(bootFilePath, available);
		Boot.Run(boot.InitFile, bindSelf: false);

		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.UseSysTray()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
			})
			.AddSysTray();

		builder.Services.AddLogging();
		builder.Services.AddMauiBlazorWebView();

		builder.Services.RegisterTP3();
		builder.Services.AddSingleton(boot);
		builder.Services.AddSingleton<Tp3ServiceProvider>();
        builder.Services.AddSingleton<IServerManager, ServerManager>();
		if (boot.IsEnabled("name-spaces")) builder.Services.AddSingleton<IService, TP3.Logic.Templates.NameSpacesService>();
		if (boot.IsEnabled("filesystem")) builder.Services.AddSingleton<IService>(_ => new TP3.Service.FileSystem.FileSystemService(boot.ConfigDirectory));
		if (boot.IsEnabled("pgp")) builder.Services.AddSingleton<IService>(_ => new TP3.Service.Pgp.PgpService(boot.ConfigDirectory));
		if (boot.IsEnabled("database")) builder.Services.AddSingleton<IService>(_ => new TP3.Service.DataBase.DataBaseService(
			Path.Combine(FileSystem.AppDataDirectory, "databases")));
		if (boot.IsEnabled("llm")) builder.Services.AddSingleton<IService, TP3.Service.LLM.LLMService>();
		if (boot.IsEnabled("remotes")) builder.Services.AddSingleton<IService, TP3.Service.Remote.RemotesService>();
		if (boot.IsEnabled("attached")) builder.Services.AddSingleton<IService>(_ => new TP3.Service.Attached.AttachedService(
			port: TP3Consts.DefaultServerPort,
			logger: _.GetRequiredService<ITP3Logger>()
		));
		if (boot.IsEnabled("webdav")) builder.Services.AddSingleton<IService>(_ => new TP3.Service.WebDav.WebDavService(
			prefix: "http://localhost:19080/",
			autoMountWindows: true,
			driveLetter: "T:"));
		if (boot.IsEnabled("ipc")) builder.Services.AddSingleton<IService>(serviceProvider =>
			{
				return new TP3.Service.IPC.IpcService(
					serviceProvider.GetRequiredService<ITP3Logger>());
			});
		if (boot.IsEnabled("personal-system")) builder.Services.AddSingleton<IService, TP3.Service.PS.PersonalSystem>();
#if ANDROID
		if (boot.IsEnabled("mobile")) builder.Services.AddSingleton<IService>(_ => new TP3.Service.Mobile.MobileService(
			AndroidSmsSender.Send, AndroidSmsSender.SendOnSim, AndroidSmsSender.GetSimCards, AndroidSmsSender.AuthorizeSimCards,
			AndroidSmsSender.GetPermissions));
#endif
		if (boot.IsEnabled("init-service")) builder.Services.AddSingleton<IService>(_ => new InitService(boot.InitFile, !boot.IsEnabled("filesystem")));

#if DEBUG
		builder.Services.AddBlazorWebViewDeveloperTools();
		//builder.Logging.AddDebug();
#endif

		var app = builder.Build();
		
		var serverManager = app.Services.GetRequiredService<IServerManager>();
		serverManager.StartServer();

		return app;
	}
}
