using System.Collections.Immutable;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace Gubb.VisualStudio;

[Export(typeof(IAsyncCompletionSourceProvider))]
[ContentType("HTML")]
[ContentType("HTMLX")]
[Name("Gubb form names")]
internal sealed class GubbCompletionSourceProvider : IAsyncCompletionSourceProvider
{
    public IAsyncCompletionSource GetOrCreate(ITextView textView) =>
        textView.Properties.GetOrCreateSingletonProperty(() => new Source(textView));

    private sealed class Source(ITextView view) : IAsyncCompletionSource
    {
        // Only the Gubb editor attaches project data to its HTML view.
        private GubbHtmlSuggestions.Completion? Find(SnapshotPoint location)
        {
            if (!view.Properties.TryGetProperty(typeof(GubbHtmlSuggestions), out GubbHtmlSuggestions data))
                return null;
            return data.At(location.Snapshot.GetText(), location.Position);
        }

        public CompletionStartData InitializeCompletion(CompletionTrigger trigger, SnapshotPoint triggerLocation,
            CancellationToken token)
        {
            if (token.IsCancellationRequested || Find(triggerLocation) is not { } result)
                return CompletionStartData.DoesNotParticipateInCompletion;
            var span = new SnapshotSpan(triggerLocation.Snapshot, result.Start, result.Length);
            return new CompletionStartData(CompletionParticipation.ProvidesItems, span);
        }

        public Task<CompletionContext> GetCompletionContextAsync(IAsyncCompletionSession session,
            CompletionTrigger trigger, SnapshotPoint triggerLocation, SnapshotSpan applicableToSpan, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var result = Find(triggerLocation);
            if (result is null || result.Start != applicableToSpan.Start.Position || result.Length != applicableToSpan.Length)
                return Task.FromResult(CompletionContext.Empty);

            var items = result.Choices.Select(choice =>
            {
                var item = new CompletionItem(choice.Name, this);
                item.Properties.AddProperty(typeof(GubbHtmlSuggestions), choice.Description);
                return item;
            });
            return Task.FromResult(new CompletionContext(items.ToImmutableArray()));
        }

        public Task<object> GetDescriptionAsync(IAsyncCompletionSession session, CompletionItem item, CancellationToken token) =>
            Task.FromResult(item.Properties[typeof(GubbHtmlSuggestions)]);
    }
}
