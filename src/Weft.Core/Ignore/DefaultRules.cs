namespace Weft.Core.Ignore;

/// <summary>
/// Written by <c>weft init</c>, and for LOOSE files only: inside a repository git decides. So
/// a blanket 'bin' or 'dist' rule cannot lose tracked files ('infra/server/dev/bin' holds 25),
/// since those come from git and never from the walk.
/// </summary>
public static class DefaultRules
{
    /// <summary>Regenerable output. Overridable.</summary>
    public const string Ignore = """
        # weft ignore: things that regenerate.
        # These apply to loose files only. Files inside a git repository are
        # decided by that repository's own .gitignore, which weft asks git about.
        # Overridable: see .weftnever for what is not.

        # Dependency trees and build output
        node_modules
        .next
        .turbo
        dist
        out
        bin
        obj
        target
        .venv
        __pycache__
        coverage
        TestResults
        Pods

        # Unity, by far the largest single contributor on a game project
        Library/
        Temp/
        Logs/
        UserSettings/

        # Generated bundles that have a source of truth elsewhere.
        # Syncing a generated artefact creates a second version of the truth,
        # which then disagrees with the first.
        ds-bundle
        _exports

        # Other synchronisers' bookkeeping. Left behind, these make two tools
        # fight over the same tree.
        .stfolder
        .stversions
        *.sync-conflict-*

        # OS and editor noise
        .DS_Store
        Thumbs.db
        desktop.ini
        *.swp
        *~
        .idea
        **/.vscode/chrome-debug-profile

        # Large regenerable archives
        *.tgz.tmp
        *.tmp
        """;

    /// <summary>
    /// Confidential, not overridable, not by --force: everything snapshotted reaches the remote.
    /// Negation is rejected here; '=name' exempts one literal name and cannot widen to a class.
    /// </summary>
    public const string Never = """
        # weft never: confidential. These are refused, and no flag overrides them.
        # Negation ('!') is a parse error here on purpose.
        # '=name' exempts one exact, literal name. No wildcards allowed.

        # Private key material
        *.pem
        *.key
        *.p12
        *.pfx
        *.jks
        *.keystore
        *.cer
        *.crt
        *.der
        id_rsa
        id_dsa
        id_ecdsa
        id_ed25519
        *.certSigningRequest

        # Environment files. '.env.example' documents variable names and carries
        # no secret, so it is exempted by exact name rather than by a pattern.
        .env
        .env.*
        =.env.example
        =.env.sample
        =.env.template

        # Cloud and service credentials.
        # Note the leading '**/': a pattern containing a '/' is anchored to the
        # root, so '.aws/credentials' would only ever match at the top level.
        **/.aws/credentials
        .npmrc
        .pypirc
        service-account*.json
        *.secret
        secrets.*

        # Anything beyond these universal classes belongs in YOUR .weftnever, not
        # in the tool's defaults. weft cannot know which of your documents are
        # sensitive, and a default list that tries to guess grows without bound
        # while still missing the case that matters. The secret scanner is the
        # backstop for content that lands somewhere unexpected.
        """;
}
