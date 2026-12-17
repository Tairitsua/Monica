namespace Monica.ApplicationModel.Annotations;

/// <summary>
/// Controls how a generated endpoint binds arguments outside the route.
/// </summary>
public enum ApiRequestBinding
{
    /// <summary>Chooses query binding for GET and DELETE and body binding otherwise.</summary>
    Auto,

    /// <summary>Binds individual simple arguments or one expanded input object from the query string.</summary>
    Query,

    /// <summary>Binds at most one JSON input, including arrays. Simple arguments require a route or query binding.</summary>
    Body,

    /// <summary>Binds a form object or file on an HTTP-only group method.</summary>
    Form
}
