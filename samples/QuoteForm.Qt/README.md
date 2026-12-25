# Quote form in Qt Designer

Compare the quantity binding in [QuoteForm.Qt.ui](../Shared/QuoteForm/QuoteForm.Qt.ui)
with the Reset button's `gubbClick`. [Program.cs](Program.cs) attaches the
generated `QuoteFormBindings` to the model and supplies the Reset handler
through `GetEventHandlers`.

[![Qt Quote form with gift wrap selected and a £33 total](../../docs/assets/screenshots/81-quote-qt.png)](../../docs/assets/screenshots/81-quote-qt.png)

The source build includes `Gubb.Qt.Compiler`. Qt Widgets Designer is optional
for visual editing. See [Quote forms](../QuoteForm/README.md) to run the
example and compare the five projects.
