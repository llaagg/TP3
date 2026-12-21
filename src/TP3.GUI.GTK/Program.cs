using Revuo.Chat.Client.Gtk;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using System;
using System.IO;
using System.Threading.Tasks;
using TP3.GUI.GTK;

class GtkProgram
{
	
	private static async Task Main(string[] args)
	{
		var builder = Host.CreateApplicationBuilder(args);
	
        builder.Services.AddLocalization();
		builder.Services.AddBlazorWebView();
		builder.Services.RegisterTP3();
		var host = builder.Configuration["host"] ?? "127.0.0.1";
		var portSetting = builder.Configuration["port"];
		var port = 5000;
		if (portSetting is not null &&
			(!int.TryParse(portSetting, out port) || port is < 1 or > 65535))
			throw new ArgumentException("The port must be an integer between 1 and 65535.");
		builder.Services.AddSingleton(sp =>
			new TP3ClientWrapper(sp.GetRequiredService<ITP3Logger>(), host, port));
		builder.Services.AddSingleton(new BlazorWebViewOptions
		{
			RootComponent = typeof(App),
			HostPath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html")
		});
		builder.Services.AddHostedService<GtkHostedService>();

		using var application = builder.Build();
		
		var logger = application.Services.GetRequiredService<ILogger<App>>();
		logger.LogInformation($"Starting");
        
		await application.RunAsync();
	}
}
