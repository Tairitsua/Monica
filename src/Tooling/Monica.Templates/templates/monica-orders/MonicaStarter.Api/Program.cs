using Monica.ApplicationModel.Annotations;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Ordering.Domain;

[assembly: ApplicationHost]

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<OrderStore>();
builder.AddMonica(monica => monica.AddApplicationEndpoints());

var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.Run();
