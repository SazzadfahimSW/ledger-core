namespace Ledger.Api.Workspaces;

public static class WorkspaceRoles
{
    public const string Owner = "owner";
    public const string Editor = "editor";
    public const string Viewer = "viewer";

    public static bool CanWrite(string role) => role is Owner or Editor;
}

public static class WellKnownWorkspaces
{
    public static readonly Guid Demo = new("00000000-0000-0000-0000-000000000001");
    public const string DemoSlug = "demo";
}

public sealed record Workspace(Guid Id, string Slug, string Name, string Kind);

public sealed record WorkspaceMembership(
    Guid WorkspaceId, string Slug, string Name, string Kind, string Role);