using OpenGCC.Bus;
using OpenGCC.Service;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "Vane Bus Service";
});

builder.Services.AddSingleton<IMessageBus, CanMessageBus>();
builder.Services.AddHostedService<BusHostWorker>();

var host = builder.Build();
host.Run();
