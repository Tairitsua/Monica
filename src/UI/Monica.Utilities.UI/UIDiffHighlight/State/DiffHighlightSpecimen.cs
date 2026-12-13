using Monica.UI.Icons;

namespace Monica.Utilities.UI.UIDiffHighlight.State;

internal sealed record DiffHighlightSpecimen(string Id, string Icon, string Original, string Updated)

{

    private const string CONFIG_ORIGINAL =
        """
        {
          "ServiceName": "Fips.Flight.Gateway",
          "Environment": "Production",
          "Endpoint": {
            "BaseUrl": "https://flight-api.zggg.internal:8443/v1",
            "Protocol": "Http2",
            "TimeoutSeconds": 15,
            "EnableCompression": true
          },
          "RetryPolicy": {
            "MaxAttempts": 3,
            "BackoffMode": "Exponential",
            "InitialDelayMs": 200
          },
          "Telemetry": {
            "SamplingRatio": 0.25,
            "LegacyTraceHeader": "X-Fips-Legacy-Id",
            "ExportIntervalSeconds": 30,
            "IncludeSqlText": false
          },
          "Cache": {
            "Provider": "Redis",
            "KeyPrefix": "fips:flight:",
            "DefaultTtlSeconds": 300,
            "SlideExpiration": true,
            "AllowAdmin": false,
            "ConnectRetry": 3,
            "SyncTimeoutMs": 5000
          },
          "RateLimit": {
            "Enabled": true,
            "PermitLimit": 240,
            "WindowSeconds": 60,
            "QueueLimit": 40
          },
          "HealthCheck": {
            "LivenessPath": "/health/live",
            "ReadinessPath": "/health/ready",
            "DegradedThresholdMs": 1500
          }
        }
        """;

    private const string CONFIG_UPDATED =
        """
        {
          "ServiceName": "Fips.Flight.Gateway",
          "Environment": "Production",
          "Endpoint": {
            "BaseUrl": "https://flight-api.zggg.internal:9443/v2",
            "Protocol": "Http2",
            "TimeoutSeconds": 30,
            "EnableCompression": true
          },
          "RetryPolicy": {
            "MaxAttempts": 5,
            "BackoffMode": "Exponential",
            "InitialDelayMs": 200,
            "MaxDelayMs": 4000
          },
          "Telemetry": {
            "SamplingRatio": 0.25,
            "ExportIntervalSeconds": 30,
            "IncludeSqlText": false
          },
          "Cache": {
            "Provider": "Redis",
            "KeyPrefix": "fips:flight:",
            "DefaultTtlSeconds": 300,
            "SlideExpiration": true,
            "AllowAdmin": false,
            "ConnectRetry": 3,
            "SyncTimeoutMs": 5000
          },
          "RateLimit": {
            "Enabled": true,
            "PermitLimit": 480,
            "WindowSeconds": 60,
            "QueueLimit": 40,
            "RejectStatusCode": 429
          },
          "HealthCheck": {
            "LivenessPath": "/health/live",
            "ReadinessPath": "/health/ready",
            "DegradedThresholdMs": 800,
            "FailureThresholdCount": 3
          }
        }
        """;

    // Preserve the intentional trailing spaces without leaving invisible spaces in the source file.
    private const string WHITESPACE_ORIGINAL =
        "ASPNETCORE_ENVIRONMENT=Production\n" +
        "MONICA_APP_ID=flash-business\n" +
        "  MONICA_LOG_LEVEL=Information\n" +
        "MONICA_CORS_ORIGINS=https://ops.zggg.internal \u0020\n" +
        "MONICA_REDIS_DB=2\n" +
        "  MONICA_KAFKA_GROUP=fips-flight-consumer \u0020\n" +
        "MONICA_DB_COMMAND_TIMEOUT=30\n" +
        "MONICA_ENABLE_SWAGGER=false";

    private const string WHITESPACE_UPDATED =
        """
        ASPNETCORE_ENVIRONMENT=production
        MONICA_APP_ID=FLASH-BUSINESS
        MONICA_LOG_LEVEL=Information
        MONICA_CORS_ORIGINS=https://ops.zggg.internal
        MONICA_REDIS_DB=4
        MONICA_KAFKA_GROUP=fips-flight-consumer
          MONICA_DB_COMMAND_TIMEOUT=30
        MONICA_ENABLE_SWAGGER=False
        """;

    private const string POLICY_ORIGINAL =
        """
        # Route & Scope Snapshot
        policy.version=2026.11.28
        policy.owner=FlightDispatch.Role
        policy.defaultAction=Allow
        # Compact serialized scope matrix (exceeds SimpleMyers 1,000-char LCS cap)
        policy.scopes=["flight:read:zggg","flight:write:zggg","flight:dispatch:zggg","flight:plan:zggg","flight:dynamic:zggg","flight:history:zggg","flight:alarm:zggg","flight:telegraph:aftn:zggg","flight:telegraph:sita:zggg","flight:route:zggg","flight:weather:metar:zggg","flight:weather:taf:zggg","flight:notam:read:zggg","flight:notam:ack:zggg","flight:slot:allocate:zggg","flight:slot:release:zggg","flight:stand:assign:zggg","flight:gate:assign:zggg","flight:crew:sync:zggg","flight:baggage:sync:zggg","flight:fuel:estimate:zggg","flight:deicing:schedule:zggg","flight:runway:status:zggg","flight:atc:clearance:zggg","flight:atc:handoff:zggg","flight:radar:track:zggg","flight:adsb:ingest:zggg","flight:mlat:ingest:zggg","flight:audit:read:zggg","flight:audit:export:zggg","flight:config:read:zggg","flight:config:stage:zggg","flight:config:apply:zggg","flight:health:probe:zggg","flight:metrics:scrape:zggg","flight:jobs:trigger:zggg","flight:jobs:pause:zggg","flight:lease:inspect:zggg","flight:sync:primary:zggg","flight:sync:secondary:zggg","flight:dispatch:archive:zggg","flight:dispatch:replay:zggg","flight:dispatch:notify:zggg","flight:legacy:bridge:v1"]
        policy.auditRetentionDays=30
        policy.strictValidation=true
        """;

    private static readonly string PolicyUpdated = POLICY_ORIGINAL
        .Replace("2026.11.28", "2026.11.30", StringComparison.Ordinal)
        .Replace("flight:legacy:bridge:v1", "flight:native:bridge:v2", StringComparison.Ordinal)
        .Replace("policy.auditRetentionDays=30", "policy.auditRetentionDays=90", StringComparison.Ordinal);

    private const string IDENTICAL =
        """
        {
          "Module": "ModuleDiffHighlight",
          "DefaultMode": "Line",
          "DefaultOutputFormat": "Html",
          "ContextLines": 3,
          "MaxCharacterDiffLength": 1000,
          "IgnoreWhitespace": false,
          "IgnoreCase": false
        }
        """;

    internal static IReadOnlyList<DiffHighlightSpecimen> All { get; } =
    [
        new("config", MoIcons.Sliders, CONFIG_ORIGINAL, CONFIG_UPDATED),
        new("calculator", MoIcons.FileCode, DiffHighlightPageState.CALCULATOR_ORIGINAL, DiffHighlightPageState.CALCULATOR_UPDATED),
        new("whitespace", MoIcons.Type, WHITESPACE_ORIGINAL, WHITESPACE_UPDATED),
        new("charlimit", MoIcons.Warning, POLICY_ORIGINAL, PolicyUpdated),
        new("identical", MoIcons.Success, IDENTICAL, IDENTICAL)
    ];

    internal static DiffHighlightSpecimen Find(string? id) => All.FirstOrDefault(specimen => specimen.Id == id) ?? All[0];
}
