using System.Security.Cryptography;
using System.Text;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Designer;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class RelativeCssSessionTests
{
    [Test]
    public void AssignRolesUnionsSharedPathRolesThenClearsAndReassignsThem()
    {
        using var temporary = new TemporaryDirectory();
        string htmlPath = Path.Combine(temporary.Path, "page.html");
        string sharedPath = Path.Combine(temporary.Path, "shared.css");
        string oldPath = Path.Combine(temporary.Path, "old.css");
        File.WriteAllText(sharedPath, ".shared { color: red; }");
        File.WriteAllText(oldPath, ".old { color: blue; }");
        var session = new RelativeCssSession();

        try
        {
            session.SyncAppliedInputs(Compile(htmlPath, HtmlFor("shared.css", "old.css")).Inputs);
            session.AssignRoles([
                (sharedPath, RelativeCssRole.Linked),
                (sharedPath, RelativeCssRole.AppTheme),
                (sharedPath, RelativeCssRole.FrameTheme),
                (oldPath, RelativeCssRole.AppTheme)
            ]);
            RelativeCssFile shared = session.Files.Single(file => file.Path == Path.GetFullPath(sharedPath));
            RelativeCssFile old = session.Files.Single(file => file.Path == Path.GetFullPath(oldPath));
            TextEditor editor = shared.Editor;
            UndoHistory history = shared.History;
            string baseline = shared.BaselineText;
            editor.Text = ".shared { color: green; }";
            Assert.That(shared.Roles, Is.EqualTo(RelativeCssRole.Linked | RelativeCssRole.AppTheme | RelativeCssRole.FrameTheme));
            Assert.That(shared.RoleLabel, Is.EqualTo("linked + app theme + frame theme"));
            Assert.That(old.Roles, Is.EqualTo(RelativeCssRole.AppTheme));
            Assert.That(shared.Editor, Is.SameAs(editor));
            Assert.That(shared.History, Is.SameAs(history));
            Assert.That(shared.IsDirty, Is.True);
            Assert.That(shared.BaselineText, Is.EqualTo(baseline));

            session.AssignRoles([(sharedPath, RelativeCssRole.FrameTheme)]);
            Assert.That(shared.Roles, Is.EqualTo(RelativeCssRole.FrameTheme));
            Assert.That(shared.RoleLabel, Is.EqualTo("frame theme"));
            Assert.That(old.Roles, Is.EqualTo(RelativeCssRole.None));
            Assert.That(shared.Editor, Is.SameAs(editor));
            Assert.That(shared.History, Is.SameAs(history));
            Assert.That(shared.IsDirty, Is.True);
            Assert.That(shared.BaselineText, Is.EqualTo(baseline));

            RelativeCssFile[] reset = session.Reset().ToArray();
            Assert.That(reset, Has.Length.EqualTo(2));
            Assert.That(session.Files, Is.Empty);
            Assert.That(session.ActiveFile, Is.Null);
            foreach (RelativeCssFile file in reset) file.Editor.Dispose();
        }
        finally { DisposeSession(session); }
    }

    [Test]
    public void DiskInputKeepsExactBaselineDigestAndUtf8Metadata()
    {
        using var temporary = new TemporaryDirectory();
        string htmlPath = Path.Combine(temporary.Path, "page.html");
        string cssPath = Path.Combine(temporary.Path, "site.css");
        const string css = ".note { width: 12px; }";
        File.WriteAllText(cssPath, css, new UTF8Encoding(false));
        const string html = "<!doctype html><html><head><link rel=\"stylesheet\" href=\"site.css\"></head><body><div><label id=\"note\" class=\"note\">Hi</label></div></body></html>";
        var session = new RelativeCssSession();

        try
        {
            IReadOnlyList<RelativeCssInput> inputs = Compile(htmlPath, html).Inputs;
            IReadOnlyList<RelativeCssFile> removed = session.SyncAppliedInputs(inputs);
            RelativeCssFile file = session.Files.Single();

            Assert.That(removed, Is.Empty);
            Assert.That(file.Path, Is.EqualTo(Path.GetFullPath(cssPath)));
            Assert.That(file.Editor.Text, Is.EqualTo(css));
            Assert.That(file.BaselineText, Is.EqualTo(css));
            Assert.That(file.BaselineSha256, Is.EqualTo(SHA256.HashData(File.ReadAllBytes(cssPath))));
            Assert.That(file.BaselineIsValidUtf8, Is.True);
            Assert.That(file.HasUtf8Bom, Is.False);
            Assert.That(inputs.Single().IsSuppliedDraft, Is.False);
        }
        finally { DisposeSession(session); }
    }

    [Test]
    public void RefreshUpdatesCleanEditorButLeavesDirtyEditorOnItsOldBaseline()
    {
        using var temporary = new TemporaryDirectory();
        string htmlPath = Path.Combine(temporary.Path, "page.html");
        string cssPath = Path.Combine(temporary.Path, "site.css");
        const string html = "<!doctype html><html><head><link rel=\"stylesheet\" href=\"site.css\"></head><body><div><label id=\"target\">Hi</label></div></body></html>";
        File.WriteAllText(cssPath, ".x { width: 1px; }");
        var session = new RelativeCssSession();

        try
        {
            session.SyncAppliedInputs(Compile(htmlPath, html).Inputs);
            RelativeCssFile file = session.Files.Single();
            string originalBaseline = file.BaselineText;
            file.Editor.Text = ".x { width: 3px; }";
            File.WriteAllText(cssPath, ".x { width: 2px; }");

            IReadOnlyList<RelativeCssInput> refreshed = Compile(htmlPath, html).Inputs;
            session.SyncAppliedInputs(refreshed);

            Assert.That(file.Editor.Text, Is.EqualTo(".x { width: 3px; }"));
            Assert.That(file.IsDirty, Is.True);
            Assert.That(file.BaselineText, Is.EqualTo(originalBaseline));
            Assert.That(session.AppliedInputs.Single().Text, Is.EqualTo(".x { width: 2px; }"));
            Assert.That(session.AppliedInputs.Single().IsSuppliedDraft, Is.False);
        }
        finally { DisposeSession(session); }
    }

    [Test]
    public void SuppliedDraftIsAppliedWithoutReplacingDirtyEditorOrDiskBaseline()
    {
        using var temporary = new TemporaryDirectory();
        string htmlPath = Path.Combine(temporary.Path, "page.html");
        string cssPath = Path.Combine(temporary.Path, "site.css");
        const string html = "<!doctype html><html><head><link rel=\"stylesheet\" href=\"site.css\"></head><body><div><label id=\"target\">Hi</label></div></body></html>";
        const string diskCss = ".x { width: 1px; }";
        const string editorCss = ".x { width: 3px; }";
        File.WriteAllText(cssPath, diskCss);
        var session = new RelativeCssSession();

        try
        {
            session.SyncAppliedInputs(Compile(htmlPath, html).Inputs);
            RelativeCssFile file = session.Files.Single();
            byte[] originalDigest = file.BaselineSha256!;
            file.Editor.Text = editorCss;
            var drafts = session.GetDirtyDrafts();

            var compiled = Compile(htmlPath, html, drafts, requireDrafts: true);
            Assert.That(compiled.Inputs.Single().IsSuppliedDraft, Is.True);
            Assert.That(compiled.Inputs.Single().BaselineSha256, Is.Null);
            session.SyncAppliedInputs(compiled.Inputs);

            Assert.That(file.Editor.Text, Is.EqualTo(editorCss));
            Assert.That(file.BaselineText, Is.EqualTo(diskCss));
            Assert.That(file.BaselineSha256, Is.EqualTo(originalDigest));
            Assert.That(session.AppliedInputs.Single().IsSuppliedDraft, Is.True);
            Assert.That(session.AppliedInputs.Single().Text, Is.EqualTo(editorCss));
        }
        finally { DisposeSession(session); }
    }

    [Test]
    public void MissingImportedDraftReportsFileAndPreservesAppliedSnapshotAndDirtyBaseline()
    {
        using var temporary = new TemporaryDirectory();
        string htmlPath = Path.Combine(temporary.Path, "page.html");
        string cssPath = Path.Combine(temporary.Path, "site.css");
        const string html = "<!doctype html><html><head><link rel=\"stylesheet\" href=\"site.css\"></head><body><div class=\"sample\">Hi</div></body></html>";
        const string diskCss = ".sample { color: #123456; }";
        const string dirtyCss = "@import \"missing.css\"; .sample { color: #c03040; }";
        File.WriteAllText(cssPath, diskCss, new UTF8Encoding(false));
        var session = new RelativeCssSession();

        try
        {
            session.SyncAppliedInputs(Compile(htmlPath, html).Inputs);
            RelativeCssFile file = session.Files.Single();
            byte[] baselineDigest = file.BaselineSha256!;
            file.Editor.Text = dirtyCss;

            var readOnFailure = new List<RelativeCssInput>();
            HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
                Compile(htmlPath, html, session.GetDirtyDrafts(), relativeCssInputsReadOnFailure: inputs => readOnFailure.AddRange(inputs)))!;

            Assert.That(error.Message, Does.Contain("missing.css"));
            Assert.That(error.File, Is.EqualTo(Path.GetFullPath(cssPath)));
            Assert.That(readOnFailure, Has.Count.EqualTo(1));
            Assert.That(readOnFailure[0].Path, Is.EqualTo(Path.GetFullPath(cssPath)));
            Assert.That(readOnFailure[0].IsSuppliedDraft, Is.True);
            Assert.That(session.AppliedInputs, Has.Count.EqualTo(1));
            Assert.That(session.AppliedInputs.Single().Text, Is.EqualTo(diskCss));
            Assert.That(session.AppliedInputs.Single().IsSuppliedDraft, Is.False);
            Assert.That(file.Editor.Text, Is.EqualTo(dirtyCss));
            Assert.That(file.IsDirty, Is.True);
            Assert.That(file.BaselineText, Is.EqualTo(diskCss));
            Assert.That(file.BaselineSha256, Is.EqualTo(baselineDigest));
            Assert.That(File.ReadAllBytes(cssPath), Is.EqualTo(Encoding.UTF8.GetBytes(diskCss)));
        }
        finally { DisposeSession(session); }
    }

    [Test]
    public void SyncRemovesCleanOrphansAndClearsRemovedActivePath()
    {
        using var temporary = new TemporaryDirectory();
        string htmlPath = Path.Combine(temporary.Path, "page.html");
        File.WriteAllText(Path.Combine(temporary.Path, "one.css"), ".one { width: 1px; }");
        File.WriteAllText(Path.Combine(temporary.Path, "two.css"), ".two { width: 2px; }");
        var session = new RelativeCssSession();
        var removed = new List<RelativeCssFile>();

        try
        {
            session.SyncAppliedInputs(Compile(htmlPath, HtmlFor("one.css", "two.css")).Inputs);
            RelativeCssFile first = session.Files.Single(file => file.Path.EndsWith("one.css", StringComparison.Ordinal));
            string secondPath = session.Files.Single(file => file.Path.EndsWith("two.css", StringComparison.Ordinal)).Path;
            session.SetActivePath(first.Path);

            removed.AddRange(session.SyncAppliedInputs(Compile(htmlPath, HtmlFor("two.css")).Inputs));

            Assert.That(removed, Has.Count.EqualTo(1));
            Assert.That(removed[0], Is.SameAs(first));
            Assert.That(session.Files.Select(file => file.Path), Is.EqualTo(new[] { secondPath }));
            Assert.That(session.ActiveFile, Is.Null);
        }
        finally
        {
            foreach (RelativeCssFile file in removed) file.Editor.Dispose();
            DisposeSession(session);
        }
    }

    [Test]
    public void SyncKeepsDirtyOrphanAndItsActiveEditor()
    {
        using var temporary = new TemporaryDirectory();
        string htmlPath = Path.Combine(temporary.Path, "page.html");
        File.WriteAllText(Path.Combine(temporary.Path, "one.css"), ".one { width: 1px; }");
        File.WriteAllText(Path.Combine(temporary.Path, "two.css"), ".two { width: 2px; }");
        var session = new RelativeCssSession();

        try
        {
            session.SyncAppliedInputs(Compile(htmlPath, HtmlFor("one.css", "two.css")).Inputs);
            RelativeCssFile first = session.Files.Single(file => file.Path.EndsWith("one.css", StringComparison.Ordinal));
            session.SetActivePath(first.Path);
            first.Editor.Text = ".one { width: 9px; }";

            IReadOnlyList<RelativeCssFile> removed = session.SyncAppliedInputs(Compile(htmlPath, HtmlFor("two.css")).Inputs);

            Assert.That(removed, Is.Empty);
            Assert.That(session.Files, Has.Count.EqualTo(2));
            Assert.That(session.ActiveFile, Is.SameAs(first));
            Assert.That(first.IsDirty, Is.True);
            Assert.That(session.GetDirtyDrafts()[first.Path].Text, Is.EqualTo(".one { width: 9px; }"));
        }
        finally { DisposeSession(session); }
    }

    [Test]
    public void RecoveryMarksInvalidUtf8ReadOnlyThenRestoresUtf8BomState()
    {
        using var temporary = new TemporaryDirectory();
        string cssPath = Path.Combine(temporary.Path, "site.css");
        File.WriteAllBytes(cssPath, [0xFF, 0xFE, 0xFD]);
        var reader = new CssCatalogueFileReader();
        var session = new RelativeCssSession();

        try
        {
            session.AddRecoveredInputs([ReadInput(reader, "site.css", cssPath)]);
            RelativeCssFile file = session.Files.Single();
            Assert.That(file.BaselineIsValidUtf8, Is.False);
            Assert.That(file.Editor.IsReadOnly, Is.True);

            const string valid = ".x { width: 4px; }";
            byte[] withBom = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(valid)];
            File.WriteAllBytes(cssPath, withBom);
            session.AddRecoveredInputs([ReadInput(new CssCatalogueFileReader(), "site.css", cssPath)]);

            Assert.That(file.BaselineIsValidUtf8, Is.True);
            Assert.That(file.Editor.IsReadOnly, Is.False);
            Assert.That(file.HasUtf8Bom, Is.True);
            Assert.That(file.Editor.Text, Is.EqualTo(valid));
            Assert.That(file.BaselineSha256, Is.EqualTo(SHA256.HashData(withBom)));
        }
        finally { DisposeSession(session); }
    }

    private static (CompiledUiDescription Description, IReadOnlyList<RelativeCssInput> Inputs,
        IReadOnlyList<RelativeHtmlPartialInput> HtmlPartials, IReadOnlyList<HtmlPartialNodeMetadata> PartialNodes) Compile(
        string htmlPath, string html, IReadOnlyDictionary<string, RelativeCssDraft>? drafts = null, bool requireDrafts = false,
        Action<IReadOnlyList<RelativeCssInput>>? relativeCssInputsReadOnFailure = null) =>
        HtmlUiCompiler.CompileWithRelativeCss(html, htmlPath, includeSourceMap: true,
            resolvedCssDrafts: drafts, requireResolvedCssDrafts: requireDrafts,
            relativeCssInputsReadOnFailure: relativeCssInputsReadOnFailure);

    private static string HtmlFor(params string[] cssFiles) =>
        $"<!doctype html><html><head>{string.Concat(cssFiles.Select(path => $"<link rel=\"stylesheet\" href=\"{path}\">"))}</head><body><div><label id=\"target\">Hi</label></div></body></html>";

    private static RelativeCssInput ReadInput(CssCatalogueFileReader reader, string identity, string path)
    {
        CssCatalogueFileReadResult data = reader.ReadWithProvenance(path, $"CSS input '{identity}'");
        return new RelativeCssInput(identity, Path.GetFullPath(path), data.Text, data.Sha256,
            data.IsValidUtf8, data.HasUtf8Bom, IsSuppliedDraft: false);
    }

    private static void DisposeSession(RelativeCssSession session)
    {
        foreach (RelativeCssFile file in session.Reset()) file.Editor.Dispose();
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        internal TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Gubb.Project.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }
        internal string Path { get; }
        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
