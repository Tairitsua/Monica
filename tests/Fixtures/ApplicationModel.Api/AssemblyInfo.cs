using System.Runtime.CompilerServices;
using ApplicationModel.Domain;
using Monica.ApplicationModel.Annotations;

[assembly: ApplicationRole("ordering.api", DomainId.Ordering)]
[assembly: InternalsVisibleTo("Test.Monica.Web")]
