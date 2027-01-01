using TP3.Service.FileSystem;
using TP3.Service.LLM;
using TP3.Service.Remote;
using TP3.Service.Pgp;
using TP3.Service.Incoming;
using TP3.Service.WebDav;
using TP3.Service.Attached;
using TP3.Service.IPC;
using TP3.Logic.Templates;
using TP3.Service.DataBase;
using TP3.Service.PS;
using TP3.Service.Mobile;
using TP3.Service.TailScale;

namespace TP3.GUI.Maui;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var bootFile = Path.Combine(FileSystem.AppDataDirectory, "config", "boot.tp3");
		var configDirectory = Path.GetDirectoryName(bootFile)!;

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
		builder.Services.AddSingleton<ServerLogger>();
		builder.Services.AddSingleton<ILocalConfigService>(new LocalConfigService(configDirectory));
		builder.Services.AddSingleton<IServerManager>(sp =>
		{
			var logger = sp.GetRequiredService<ServerLogger>();
			return new ServerManager(logger, bootFile, CreateServiceFactories(bootFile, logger));
		});

#if DEBUG
		builder.Services.AddBlazorWebViewDeveloperTools();
		//builder.Logging.AddDebug();
#endif

		var app = builder.Build();

		var serverManager = app.Services.GetRequiredService<IServerManager>();
		serverManager.StartServer();

		return app;
	}

	private static List<IServiceDescriptor> CreateServiceFactories(string bootFile, ITP3Logger logger)
	{
		var listOfServiceFactories = new List<IServiceDescriptor>
		{
			// bind - command
			new ServiceDescriptor<NameSpacesService>(true, () => new NameSpacesService(),
				"name-spaces"),
			// filesystem service
			new ServiceDescriptor<FileSystemService>(true, () => new FileSystemService(),
				"filesystem"),
			// load init file
			new ServiceDescriptor<InitService>(true,
				() => new InitService(Path.Combine(Path.GetDirectoryName(bootFile)!, "init")),
				"init-service"),

			new ServiceDescriptor<PgpService>(true, () => new PgpService(),
				"pgp"),
			new ServiceDescriptor<IncomingService>(true, () => new IncomingService(),
				"incoming"),

			new ServiceDescriptor<TailScaleService>(true, () => new TailScaleService(logger: logger),
				"tailscale"),

			new ServiceDescriptor<DataBaseService>(true, () => new DataBaseService(
				Path.Combine(FileSystem.AppDataDirectory, "databases")),
				"database"),
			new ServiceDescriptor<RemotesService>(true, () => new RemotesService(logger),
				"remotes"),
			new ServiceDescriptor<PersonalSystem>(true, () => new PersonalSystem(),
				"personal-system"),
			new ServiceDescriptor<LLMService>(true, () => new LLMService(),
				"llm"),

			new ServiceDescriptor<WebDavService>(false, () => new WebDavService(logger: logger),
				"webdav"),
			new ServiceDescriptor<AttachedService>(false, () => new AttachedService(logger: logger),
				"attached"),
			new ServiceDescriptor<IpcService>(false, () => new IpcService(logger: logger),
				"ipc")
		};

#if ANDROID
		listOfServiceFactories.Add(new ServiceDescriptor<MobileService>(true, () => new MobileService(
				AndroidSmsSender.Send, AndroidSmsSender.SendOnSim,
				AndroidSmsSender.GetSimCards,
				AndroidSmsSender.AuthorizeSimCards,
				AndroidSmsSender.GetPermissions),
				"mobile"));
#endif

		return listOfServiceFactories;
	}

	internal static async Task EnsureLocalClientPeerApprovedAsync(string configDirectory)
	{
		var fingerprint = await TP3.Service.Pgp.PgpClientAuthenticator
			.EnsureClientFingerprintAsync()
			.ConfigureAwait(false);
		var peersDirectory = Path.Combine(configDirectory, "incoming", "peers");
		Directory.CreateDirectory(peersDirectory);
		foreach (var file in Directory.EnumerateFiles(peersDirectory))
		{
			try
			{
				var content = await File.ReadAllTextAsync(file).ConfigureAwait(false);
				if (TP3.Service.Pgp.PeerApprovalRegistry.Parse(content).Find(fingerprint) is not null)
					return;
			}
			catch
			{
				// Ignore unrelated or malformed peer files; another entry may still match or local will be added.
			}
		}

		var localPeerPath = Path.Combine(peersDirectory, "local");
		if (!File.Exists(localPeerPath))
			await File.WriteAllTextAsync(localPeerPath, $"{fingerprint} ro\n").ConfigureAwait(false);
	}
}
