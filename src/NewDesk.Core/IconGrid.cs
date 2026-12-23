using System.Text.Json;

namespace NewDesk.Core;

/// <summary>A place on the desktop's grid: column from the reading-start side, row from the top.</summary>
public readonly record struct Cell(int Col, int Row);

/// <summary>
/// Where an icon sits when "align icons to grid" is off: its top-left corner, in device-independent
/// pixels from the reading-start side and the top of the icon area.
/// </summary>
public readonly record struct FreeSpot(int X, int Y);

/// <summary>
/// Where each icon of one folder sits on the desktop grid. Icons the user placed keep their cell;
/// others take the first free cell, going down each column and then to the next column, as on
/// Windows' desktop. Two icons never share a cell.
/// </summary>
public sealed class IconGrid
{
    private readonly Dictionary<string, Cell> _cells;
    private readonly Dictionary<Cell, string> _taken = [];
    private readonly Dictionary<string, FreeSpot> _free = new(StringComparer.OrdinalIgnoreCase);
    private int _rows = 1;

    public IconGrid(IReadOnlyDictionary<string, Cell>? saved = null, IReadOnlyDictionary<string, FreeSpot>? free = null)
    {
        _cells = new Dictionary<string, Cell>(StringComparer.OrdinalIgnoreCase);
        if (free is not null)
            foreach (var (key, spot) in free)
                if (spot.X >= 0 && spot.Y >= 0) _free[key] = spot;
        if (saved is null) return;
        foreach (var (key, cell) in saved)
        {
            if (cell.Col < 0 || cell.Row < 0 || _taken.ContainsKey(cell)) continue;
            _cells[key] = cell;
            _taken[cell] = key;
        }
    }

    /// <summary>
    /// Cells that new and moved icons don't go to (the desktop's widgets cover them). Icons already there
    /// stay; only placing skips these cells.
    /// </summary>
    public Func<Cell, bool>? Blocked { get; set; }

    private bool IsOpen(Cell cell) => !_taken.ContainsKey(cell) && Blocked?.Invoke(cell) != true;

    /// <summary>Raised when a cell changed, so the caller can save.</summary>
    public event Action? Changed;

    public int Rows => _rows;

    /// <summary>Every icon's cell, for saving.</summary>
    public IReadOnlyDictionary<string, Cell> Cells => _cells;

    /// <summary>Icons placed freely (grid alignment off), for saving. Every such icon also keeps a cell.</summary>
    public IReadOnlyDictionary<string, FreeSpot> FreeSpots => _free;

    /// <summary>Where the icon was put freely, or null when it sits in its cell.</summary>
    public FreeSpot? FreeOf(string key) => _free.TryGetValue(key, out var spot) ? spot : null;

    /// <summary>Puts an icon at a free spot (grid alignment off). Its cell stays reserved, so new icons don't land under it.</summary>
    public void SetFree(string key, FreeSpot spot)
    {
        _free[key] = new FreeSpot(Math.Max(0, spot.X), Math.Max(0, spot.Y));
        Changed?.Invoke();
    }

    /// <summary>
    /// Moves icons freely (grid alignment off): each keeps its exact spot and reserves the free cell nearest to
    /// the cell under it. Other icons are never pushed aside; on a free desktop icons may overlap, as on Windows.
    /// </summary>
    public void MoveFree(IReadOnlyList<(string Key, Cell Cell, FreeSpot Spot)> moves)
    {
        if (moves.Count == 0) return;
        foreach (var (key, _, _) in moves) Remove(key);
        foreach (var (key, cell, spot) in moves)
        {
            Set(key, NearestFree(cell));
            _free[key] = new FreeSpot(Math.Max(0, spot.X), Math.Max(0, spot.Y));
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Sets how many rows fit on the screen. Icons below the last row (the screen got smaller) move to
    /// free cells; the next <see cref="CellOf"/> call places them.
    /// </summary>
    public void SetRows(int rows)
    {
        rows = Math.Max(1, rows);
        if (rows == _rows) return;
        _rows = rows;
        foreach (var (key, cell) in _cells.Where(c => c.Value.Row >= rows).ToList())
        {
            _cells.Remove(key);
            _taken.Remove(cell);
        }
    }

    /// <summary>The icon's cell; an icon seen for the first time gets the first free cell (or <paramref name="wanted"/> if that is free).</summary>
    public Cell CellOf(string key, Cell? wanted = null)
    {
        if (_cells.TryGetValue(key, out var cell)) return cell;
        cell = wanted is { } w && w.Row < _rows && w.Col >= 0 && w.Row >= 0 ? NearestFree(w) : FirstFree();
        Set(key, cell);
        Changed?.Invoke();
        return cell;
    }

    public bool Has(string key) => _cells.ContainsKey(key);

    /// <summary>
    /// Puts icons where the user dropped them. An icon already in a target cell moves to the free cell
    /// nearest to it. Targets that are off the grid or taken by another moved icon go to the nearest free cell.
    /// </summary>
    public void Move(IReadOnlyList<(string Key, Cell Target)> moves)
    {
        if (moves.Count == 0) return;
        var moving = moves.Select(m => m.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in moving)
        {
            Remove(key);
            _free.Remove(key); // put back on the grid
        }
        var displaced = new List<(string Key, Cell Was)>();
        foreach (var (key, target) in moves)
        {
            var clamped = new Cell(Math.Max(0, target.Col), Math.Clamp(target.Row, 0, _rows - 1));
            // Dropped on a widget: the nearest cell beside it.
            if (Blocked?.Invoke(clamped) == true) clamped = NearestFree(clamped);
            if (_taken.TryGetValue(clamped, out var other))
            {
                if (moving.Contains(other)) clamped = NearestFree(clamped);
                else
                {
                    Remove(other);
                    displaced.Add((other, clamped));
                }
            }
            Set(key, clamped);
        }
        foreach (var (key, was) in displaced) Set(key, NearestFree(was));
        Changed?.Invoke();
    }

    /// <summary>
    /// Puts icons in this order, down each column and then to the next one (sorting the desktop). Icons not
    /// named (hidden now, or not read yet) lose their place and get a free one when they show again.
    /// </summary>
    public void Arrange(IReadOnlyList<string> keys)
    {
        _cells.Clear();
        _taken.Clear();
        _free.Clear();
        foreach (var key in keys)
            if (!_cells.ContainsKey(key)) Set(key, FirstFree());
        Changed?.Invoke();
    }

    /// <summary>Puts every icon back where it was (undoes a sort). Icons added since keep their cell, or move if it is needed.</summary>
    public void Restore(IReadOnlyDictionary<string, Cell> cells, IReadOnlyDictionary<string, FreeSpot> free)
    {
        var since = _cells.Where(c => !cells.ContainsKey(c.Key)).ToList();
        _cells.Clear();
        _taken.Clear();
        _free.Clear();
        foreach (var (key, cell) in cells) Set(key, cell);
        foreach (var (key, spot) in free) _free[key] = spot;
        foreach (var (key, cell) in since) Set(key, NearestFree(cell));
        Changed?.Invoke();
    }

    /// <summary>The icon is gone (deleted, renamed or moved away): its cell is free again.</summary>
    public void Forget(string key)
    {
        var free = _free.Remove(key);
        if (Remove(key) || free) Changed?.Invoke();
    }

    /// <summary>Gives the cell of an icon to its new name (after a rename).</summary>
    public void Rename(string oldKey, string newKey)
    {
        if (!_cells.TryGetValue(oldKey, out var cell) || _cells.ContainsKey(newKey)) return;
        Remove(oldKey);
        Set(newKey, cell);
        if (_free.Remove(oldKey, out var spot)) _free[newKey] = spot;
        Changed?.Invoke();
    }

    private Cell FirstFree()
    {
        for (var col = 0; ; col++)
            for (var row = 0; row < _rows; row++)
                if (col > 1000 ? !_taken.ContainsKey(new Cell(col, row)) : IsOpen(new Cell(col, row))) return new Cell(col, row);
    }

    /// <summary>The free cell closest to <paramref name="target"/> (the target itself if free).</summary>
    private Cell NearestFree(Cell target)
    {
        target = new Cell(Math.Max(0, target.Col), Math.Clamp(target.Row, 0, _rows - 1));
        if (IsOpen(target)) return target;
        for (var radius = 1; radius < 400; radius++)
        {
            Cell? best = null;
            var bestDistance = double.MaxValue;
            for (var dc = -radius; dc <= radius; dc++)
                for (var dr = -radius; dr <= radius; dr++)
                {
                    if (Math.Max(Math.Abs(dc), Math.Abs(dr)) != radius) continue;
                    var cell = new Cell(target.Col + dc, target.Row + dr);
                    if (cell.Col < 0 || cell.Row < 0 || cell.Row >= _rows || !IsOpen(cell)) continue;
                    var distance = dc * dc + dr * dr + (dc != 0 ? 0.1 : 0); // ties: stay in the same column
                    if (distance < bestDistance) (best, bestDistance) = (cell, distance);
                }
            if (best is { } found) return found;
        }
        return FirstFree();
    }

    private void Set(string key, Cell cell)
    {
        _cells[key] = cell;
        _taken[cell] = key;
    }

    private bool Remove(string key)
    {
        if (!_cells.Remove(key, out var cell)) return false;
        _taken.Remove(cell);
        return true;
    }
}

/// <summary>The icon cells of every desktop folder, in NewDesk's own file. Free spots use the same [x, y] format in a file of their own.</summary>
public static class IconGridFile
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Folder (lower case) to icon name to [column, row]. Missing or damaged gives an empty set.</summary>
    public static Dictionary<string, Dictionary<string, Cell>> Load(string file)
    {
        var result = new Dictionary<string, Dictionary<string, Cell>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(file)) return result;
            var raw = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int[]>>>(File.ReadAllText(file));
            if (raw is null) return result;
            foreach (var (folder, icons) in raw)
            {
                if (icons is null) continue;
                var cells = new Dictionary<string, Cell>(StringComparer.OrdinalIgnoreCase);
                foreach (var (name, pair) in icons)
                    if (pair is { Length: 2 } && pair[0] >= 0 && pair[1] >= 0) cells[name] = new Cell(pair[0], pair[1]);
                result[folder] = cells;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            result.Clear();
        }
        return result;
    }

    public static void Save(string file, IReadOnlyDictionary<string, IReadOnlyDictionary<string, Cell>> grids)
    {
        var raw = grids.ToDictionary(g => g.Key, g => g.Value.ToDictionary(c => c.Key, c => new[] { c.Value.Col, c.Value.Row }));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(raw, Json));
        File.Move(temp, file, overwrite: true);
    }
}
