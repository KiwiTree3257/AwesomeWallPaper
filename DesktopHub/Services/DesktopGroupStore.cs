using System.IO;
using System.Text.Json;
using DesktopHub.Models;

namespace DesktopHub.Services;

public sealed class DesktopGroupStore
{
    private const int CurrentSchemaVersion = 2;
    private const int PreviousSchemaVersion = 1;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _statePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AwesomeWallPaper",
        "desktop-groups.json");

    public DesktopGroupState Load()
    {
        if (!File.Exists(_statePath))
        {
            return new DesktopGroupState();
        }

        var json = File.ReadAllText(_statePath);
        var state = JsonSerializer.Deserialize<DesktopGroupState>(json)
            ?? throw new InvalidDataException("The saved desktop group file is empty or invalid.");
        if (state.SchemaVersion == PreviousSchemaVersion)
        {
            state.SchemaVersion = CurrentSchemaVersion;
        }
        ValidateAndNormalize(state);
        return state;
    }

    public void Save(DesktopGroupState state)
    {
        ValidateAndNormalize(state);
        var directory = Path.GetDirectoryName(_statePath)
            ?? throw new InvalidOperationException("The desktop group settings directory could not be resolved.");
        Directory.CreateDirectory(directory);

        var temporaryPath = _statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(temporaryPath, _statePath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private static void ValidateAndNormalize(DesktopGroupState state)
    {
        if (state.SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException($"Unsupported desktop group schema version: {state.SchemaVersion}.");
        }
        if (state.Groups is null) throw new InvalidDataException("The desktop group list is missing.");
        if (state.DesktopItemPositions is null)
            throw new InvalidDataException("The desktop item position list is missing.");
        if (!Enum.IsDefined(state.ArrangeDirection) || !Enum.IsDefined(state.SortOrder) || !Enum.IsDefined(state.SortCriteria))
            throw new InvalidDataException("The desktop icon arrangement options are invalid.");
        if (state.GridSpacing is < 80 or > 160 || state.IconSize is < 24 or > 64
            || state.GridSpacing < state.IconSize + 26)
            throw new InvalidDataException("The icon grid spacing and icon size are outside the supported range or would make icons overlap.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var assignedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in state.Groups)
        {
            if (group is null) throw new InvalidDataException("The desktop group list contains a null entry.");
            if (string.IsNullOrWhiteSpace(group.Id) || !ids.Add(group.Id))
            {
                throw new InvalidDataException("Desktop group IDs must be present and unique.");
            }

            group.Name = group.Name?.Trim() ?? string.Empty;
            if (group.Name.Length is 0 or > 64 || group.Name.Any(char.IsControl) || !names.Add(group.Name))
            {
                throw new InvalidDataException("Desktop group names must be unique, non-empty, and no longer than 64 characters.");
            }
            if (group.ItemPaths is null) throw new InvalidDataException($"The item list for group '{group.Name}' is missing.");
            if (group.ItemPositions is null) throw new InvalidDataException($"The item position list for group '{group.Name}' is missing.");
            if (group.PositionX.HasValue != group.PositionY.HasValue)
            {
                throw new InvalidDataException($"Group '{group.Name}' must have both position coordinates or neither.");
            }
            if (group.Width.HasValue != group.Height.HasValue
                || (group.Width is int width && (width < 180 || width > 16384))
                || (group.Height is int height && (height < 128 || height > 16384)))
            {
                throw new InvalidDataException($"Group '{group.Name}' has invalid dimensions.");
            }

            var groupPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < group.ItemPaths.Count; index++)
            {
                var itemPath = group.ItemPaths[index];
                if (string.IsNullOrWhiteSpace(itemPath) || !Path.IsPathFullyQualified(itemPath))
                {
                    throw new InvalidDataException($"Group '{group.Name}' contains an invalid Desktop item path.");
                }

                var normalizedPath = Path.GetFullPath(itemPath);
                if (!assignedPaths.Add(normalizedPath))
                {
                    throw new InvalidDataException($"Desktop item '{normalizedPath}' is assigned to more than one group.");
                }
                group.ItemPaths[index] = normalizedPath;
                groupPaths.Add(normalizedPath);
            }

            var normalizedPositions = new Dictionary<string, DesktopGroupItemPosition>(StringComparer.OrdinalIgnoreCase);
            foreach (var (itemPath, position) in group.ItemPositions)
            {
                if (string.IsNullOrWhiteSpace(itemPath) || !Path.IsPathFullyQualified(itemPath))
                {
                    throw new InvalidDataException($"Group '{group.Name}' contains an invalid item position path.");
                }
                if (position is null || position.X < 0 || position.Y < 0 || position.X > 1_000_000 || position.Y > 1_000_000)
                {
                    throw new InvalidDataException($"Group '{group.Name}' contains an invalid item position.");
                }

                var normalizedPath = Path.GetFullPath(itemPath);
                if (groupPaths.Contains(normalizedPath))
                    normalizedPositions[normalizedPath] = position;
            }
            group.ItemPositions = normalizedPositions;
        }

        var normalizedDesktopPositions = new Dictionary<string, DesktopGroupItemPosition>(StringComparer.OrdinalIgnoreCase);
        foreach (var (itemPath, position) in state.DesktopItemPositions)
        {
            if (string.IsNullOrWhiteSpace(itemPath) || !Path.IsPathFullyQualified(itemPath))
                throw new InvalidDataException("The saved desktop positions contain an invalid item path.");
            if (position is null || position.X < 0 || position.Y < 0 || position.X > 1_000_000 || position.Y > 1_000_000)
                throw new InvalidDataException($"The saved desktop position for '{itemPath}' is invalid.");

            normalizedDesktopPositions[Path.GetFullPath(itemPath)] = position;
        }
        state.DesktopItemPositions = normalizedDesktopPositions;
    }
}
