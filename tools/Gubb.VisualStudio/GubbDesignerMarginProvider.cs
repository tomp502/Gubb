using System.ComponentModel.Composition;
using System;
using System.IO;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.Utilities;

namespace Gubb.VisualStudio;

[Export(typeof(IWpfTextViewMarginProvider))]
[Name(MarginName)]
[Order(After = PredefinedMarginNames.Top)]
[MarginContainer(PredefinedMarginNames.Top)]
[ContentType("text")]
[TextViewRole(PredefinedTextViewRoles.Document)]
internal sealed class GubbDesignerMarginProvider : IWpfTextViewMarginProvider
{
    public const string MarginName = "GubbDesignerMargin";
    private readonly ITextDocumentFactoryService _documents;
    private readonly IEditorOperationsFactoryService _operations;

    [ImportingConstructor]
    public GubbDesignerMarginProvider(ITextDocumentFactoryService documents, IEditorOperationsFactoryService operations)
    {
        _documents = documents;
        _operations = operations;
    }

    public IWpfTextViewMargin CreateMargin(IWpfTextViewHost textViewHost, IWpfTextViewMargin containerMargin)
    {
        IWpfTextView view = textViewHost.TextView;
        ITextBuffer documentBuffer = view.TextDataModel.DocumentBuffer;
        if (_documents.TryGetTextDocument(documentBuffer, out ITextDocument document) &&
            !(Path.GetExtension(document.FilePath).Equals(".html", StringComparison.OrdinalIgnoreCase) ||
              Path.GetExtension(document.FilePath).Equals(".htm", StringComparison.OrdinalIgnoreCase)))
        {
            return null!;
        }

        return new DesignerMargin(textViewHost, _operations.GetEditorOperations(view));
    }
}
