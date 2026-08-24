using AudioAyatori.DriverClient;
using AudioAyatori.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "Audio Ayatori Control Service";
});
builder.Services.AddSingleton<IVirtualCableDriverClient, WindowsVirtualCableDriverClient>();
builder.Services.AddSingleton<ICableConfigurationStore>(_ =>
    new FileCableConfigurationStore(
        ServicePaths.DesiredCableConfiguration,
        enforceSecureDirectory: true));
builder.Services.AddSingleton<CableControlService>();
builder.Services.AddSingleton<IPipeServerFactory, SecurePipeServerFactory>();
builder.Services.AddHostedService<DesiredCableReconciler>();
builder.Services.AddHostedService<PortControlWorker>();

await builder.Build().RunAsync();
