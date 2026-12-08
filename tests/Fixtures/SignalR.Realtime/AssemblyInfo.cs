using System.Runtime.CompilerServices;
using ApplicationModel.Domain;
using Monica.ApplicationModel.Annotations;

[assembly: ApplicationRole("ordering.realtime", DomainId.Ordering)]
[assembly: InternalsVisibleTo("Test.Monica.Messaging")]
