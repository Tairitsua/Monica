using Monica.ApplicationModel.Models;
using Monica.Core.Modularity.Extensions;
using Monica.Reference.Api.Composition;

if (OperationManifest.TryExport<Monica.Generated.GeneratedApplicationManifest>(args)) return;

var builder = WebApplication.CreateBuilder(args);
builder.AddMonica(monica => monica.ConfigureReferenceApplication());

var app = builder.Build();
app.UseMonica();
app.MapReferenceOverview();
app.MapMonica();
app.Run();
