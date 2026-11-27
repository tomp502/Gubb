using Gubb.Controls;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Drawing;

internal sealed record PreparedInlineParagraph(PreparedInlineTextLayout Text, IReadOnlyList<UiElement> Owners);
