using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// Task 72: the shared document model behind the prototype unified workspace. A document owns exactly one
/// view and reports its own dirty / save / undo / redo capability; the workspace never reaches into the
/// control to guess. All loaded resources are read through the one GameData the host passed in, so opening
/// a Studio tab never creates a second data.win lifetime.
/// </summary>
public enum StudioDocumentKind
{
    Resource,
    Code,
    Notes,
}

public interface IStudioDocument : IDisposable
{
    string Id { get; }
    string Title { get; }
    StudioDocumentKind Kind { get; }
    Control View { get; }
    bool IsDirty { get; }
    bool CanSave { get; }
    bool CanUndo { get; }
    bool CanRedo { get; }
    string? SourcePath { get; }
    bool Save();
    void Undo();
    void Redo();
}

public interface IStudioModule
{
    string Id { get; }
    string Title { get; }
    string Description { get; }
    IStudioDocument? Create(StudioModuleContext context);
}

/// <summary>
/// Everything a module may see. GameData is borrowed, never owned: the host keeps the single UndertaleData
/// lifetime and disposes it only after every Studio window is gone.
/// </summary>
public sealed record StudioModuleContext(
    GameData Game,
    string DataPath,
    string? ProjectRoot,
    int Chapter,
    IReadOnlyList<string> ResourceNames,
    Action<string> Log);

public static class StudioResources
{
    /// <summary>Names the symbol index may treat as host resources (same list the EditorForm injects into CodeWorkspace).</summary>
    public static string[] Names(GameData game)
    {
        ArgumentNullException.ThrowIfNull(game);
        var data = game.Data;
        var names = new List<string>();
        if (data.Rooms != null) names.AddRange(data.Rooms.Select(r => GameData.Name(r.Name)));
        if (data.GameObjects != null) names.AddRange(data.GameObjects.Select(o => GameData.Name(o.Name)));
        if (data.Sprites != null) names.AddRange(data.Sprites.Select(s => GameData.Name(s.Name)));
        if (data.Backgrounds != null) names.AddRange(data.Backgrounds.Select(b => GameData.Name(b.Name)));
        if (data.Fonts != null) names.AddRange(data.Fonts.Select(f => GameData.Name(f.Name)));
        if (data.Sounds != null) names.AddRange(data.Sounds.Select(s => GameData.Name(s.Name)));
        if (data.Scripts != null) names.AddRange(data.Scripts.Select(s => GameData.Name(s.Name)));
        if (data.Shaders != null) names.AddRange(data.Shaders.Select(s => GameData.Name(s.Name)));
        if (data.Sequences != null) names.AddRange(data.Sequences.Select(s => GameData.Name(s.Name)));
        if (data.Paths != null) names.AddRange(data.Paths.Select(p => GameData.Name(p.Name)));
        return names.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

/// <summary>Small delegate-backed module, used by the self-test and by future editor modules.</summary>
public sealed class StudioModule : IStudioModule
{
    private readonly Func<StudioModuleContext, IStudioDocument?> _factory;

    public StudioModule(string id, string title, string description, Func<StudioModuleContext, IStudioDocument?> factory)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Title = title ?? throw new ArgumentNullException(nameof(title));
        Description = description ?? string.Empty;
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    public string Id { get; }
    public string Title { get; }
    public string Description { get; }
    public IStudioDocument? Create(StudioModuleContext context) => _factory(context);
}

public sealed class StudioModuleRegistry
{
    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9._-]{1,63}$", RegexOptions.CultureInvariant);
    private readonly Dictionary<string, IStudioModule> _modules = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<IStudioModule> Modules =>
        _modules.Values.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();

    public bool Register(IStudioModule module, out string error)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (string.IsNullOrWhiteSpace(module.Id) || !IdPattern.IsMatch(module.Id))
        {
            error = "module id must be 2-64 chars of a-z, 0-9, dot, underscore or dash";
            return false;
        }
        if (string.IsNullOrWhiteSpace(module.Title))
        {
            error = "module title is empty";
            return false;
        }
        if (_modules.ContainsKey(module.Id))
        {
            error = "a module with id '" + module.Id + "' is already registered";
            return false;
        }
        _modules[module.Id] = module;
        error = string.Empty;
        return true;
    }

    public bool TryCreate(string id, StudioModuleContext context, out IStudioDocument? document, out string error)
    {
        document = null;
        if (!_modules.TryGetValue(id, out var module))
        {
            error = "unknown module: " + id;
            return false;
        }
        try
        {
            document = module.Create(context);
            if (document == null)
            {
                error = "module '" + id + "' declined to create a document";
                return false;
            }
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = "module '" + id + "' failed: " + ex.Message;
            return false;
        }
    }
}

/// <summary>
/// Read-only text tab (resource summary / workspace overview). Read-only documents are never dirty and
/// never claim Save / Undo / Redo, which keeps the unified command bar honest.
/// </summary>
public sealed class StudioTextDocument : IStudioDocument
{
    private readonly RichTextBox _view;

    public StudioTextDocument(string id, string title, string text, string? sourcePath = null, StudioDocumentKind kind = StudioDocumentKind.Resource)
    {
        Id = id;
        Title = title;
        SourcePath = sourcePath;
        Kind = kind;
        _view = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Bg1,
            ForeColor = Theme.Text,
            Font = Theme.Mono(9.5f),
            DetectUrls = false,
            Text = text ?? string.Empty,
        };
    }

    public string Id { get; }
    public string Title { get; }
    public StudioDocumentKind Kind { get; }
    public Control View => _view;
    public bool IsDirty => false;
    public bool CanSave => false;
    public bool CanUndo => false;
    public bool CanRedo => false;
    public string? SourcePath { get; }
    public bool Save() => false;
    public void Undo() { }
    public void Redo() { }
    public void Dispose() => _view.Dispose();
}

/// <summary>
/// Adapter that makes the existing CodeWorkspace UserControl a Studio document. It borrows the host's
/// GameData only through the context's resource names; the code pane continues to own its files.
/// </summary>
public sealed class CodeWorkspaceDocument : IStudioDocument
{
    private readonly CodeWorkspace _workspace;
    private readonly Action<string> _log;

    public CodeWorkspaceDocument(CodeWorkspace workspace, Action<string> log)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _log = log ?? (_ => { });
        _workspace.StatusChanged += _log;
    }

    public string Id => "code-workspace";
    public string Title => "Code Workspace";
    public StudioDocumentKind Kind => StudioDocumentKind.Code;
    public Control View => _workspace;
    public bool IsDirty => _workspace.IsDirty;
    public bool CanSave => !_workspace.Editor.ReadOnly;
    public bool CanUndo => !_workspace.Editor.ReadOnly && _workspace.Editor.CanUndoText;
    public bool CanRedo => !_workspace.Editor.ReadOnly && _workspace.Editor.CanRedoText;
    public string? SourcePath => _workspace.CurrentFile;

    public bool Save() => _workspace.Save(_workspace.CurrentFile);
    public void Undo() => _workspace.UndoInEditor();
    public void Redo() => _workspace.RedoInEditor();

    public void Dispose()
    {
        _workspace.StatusChanged -= _log;
        _workspace.Dispose();
    }
}

/// <summary>Task 72: first existing editor exposed as a module (the code pane already existed in EditorForm).</summary>
public sealed class CodeWorkspaceModule : IStudioModule
{
    public string Id => "code-workspace";
    public string Title => "Code Workspace";
    public string Description => "Live / mods / vanilla scripts with the symbols index, hot reload and dr-api.log tail.";

    public IStudioDocument? Create(StudioModuleContext context)
    {
        var workspace = new CodeWorkspace { Dock = DockStyle.Fill };
        workspace.SetProjectRoot(context.ProjectRoot);
        workspace.SetVanillaSource(context.DataPath, context.Chapter);
        workspace.SetResourceNames(context.ResourceNames);
        workspace.EnsureLoaded();
        return new CodeWorkspaceDocument(workspace, context.Log);
    }
}

/// <summary>
/// The workspace state machine: open / activate / close documents, expose the active document and route the
/// unified Save / Undo / Redo commands. Dirty documents are never closed without an explicit confirmation.
/// </summary>
public sealed class StudioWorkspaceModel : IDisposable
{
    private readonly List<IStudioDocument> _documents = new();
    private IStudioDocument? _active;
    private bool _disposed;

    public StudioWorkspaceModel(StudioModuleContext context, StudioModuleRegistry? registry = null,
        EditorExtensionRegistry? extensions = null)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
        Registry = registry ?? new StudioModuleRegistry();
        Extensions = extensions ?? new EditorExtensionRegistry();
    }

    public StudioModuleContext Context { get; }
    public StudioModuleRegistry Registry { get; }

    /// <summary>Task 73: editor plugins are borrowed from the host's single plugin load; the model only owns
    /// their editor contributions and unregisters them before the window goes away.</summary>
    public EditorExtensionRegistry Extensions { get; }
    public IReadOnlyList<IStudioDocument> Documents => _documents;
    public IStudioDocument? Active => _active;
    public int DocumentCount => _documents.Count;
    public int DirtyCount => _documents.Count(d => d.IsDirty);
    public event Action? Changed;

    public IStudioDocument Open(IStudioDocument document)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(document);
        var existing = _documents.FirstOrDefault(d => string.Equals(d.Id, document.Id, StringComparison.Ordinal));
        if (existing != null)
        {
            if (!ReferenceEquals(existing, document)) document.Dispose();
            Activate(existing);
            return existing;
        }
        _documents.Add(document);
        _active = document;
        Notify();
        return document;
    }

    public bool Activate(IStudioDocument? document)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (document == null || !_documents.Contains(document)) return false;
        if (ReferenceEquals(_active, document)) return true;
        _active = document;
        Notify();
        return true;
    }

    /// <summary>Closes one document. A dirty document is only closed when <paramref name="confirmClose"/> returns true.</summary>
    public bool Close(IStudioDocument document, Func<IStudioDocument, bool>? confirmClose = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int index = _documents.IndexOf(document);
        if (index < 0) return false;
        if (document.IsDirty && (confirmClose == null || !confirmClose(document))) return false;
        _documents.RemoveAt(index);
        document.Dispose();
        if (ReferenceEquals(_active, document))
            _active = _documents.Count == 0 ? null : _documents[Math.Min(index, _documents.Count - 1)];
        Notify();
        return true;
    }

    /// <summary>
    /// Confirms every dirty document before closing anything: a cancel halfway through must not leave the
    /// workspace with some documents already destroyed.
    /// </summary>
    public bool CloseAll(Func<IStudioDocument, bool>? confirmClose = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (var dirty in _documents.Where(d => d.IsDirty).ToList())
            if (confirmClose == null || !confirmClose(dirty)) return false;
        foreach (var document in _documents.ToList())
        {
            _documents.Remove(document);
            document.Dispose();
        }
        _active = null;
        Notify();
        return true;
    }

    public bool SaveActive() => _active is { CanSave: true } doc && doc.Save();

    public bool UndoActive()
    {
        if (_active is not { CanUndo: true } doc) return false;
        doc.Undo();
        Notify();
        return true;
    }

    public bool RedoActive()
    {
        if (_active is not { CanRedo: true } doc) return false;
        doc.Redo();
        Notify();
        return true;
    }

    public IStudioDocument? OpenModule(string id, out string error)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Registry.TryCreate(id, Context, out var document, out error) || document == null) return null;
        return Open(document);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var document in _documents) document.Dispose();
        _documents.Clear();
        _active = null;
        try { Extensions.UnregisterAll(Context.Log); }
        catch (Exception ex) { Context.Log("editor extension unload failed: " + ex.Message); }
        Changed = null;
    }

    private void Notify() => Changed?.Invoke();
}