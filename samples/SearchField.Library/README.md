# Reusable SearchField

[SearchField.cs](SearchField.cs) exposes a `Query` and raises `Submitted`,
`Previous` and `Next`. The application decides what to search and how to
show a result. The library owns the [form](SearchField.html) and its
[default styles](SearchField.css).

[![SearchField in use](../../docs/assets/screenshots/14-searchfield-lit.png)](../../docs/assets/screenshots/14-searchfield-lit.png)

To try two independent instances, run [SearchField.Consumer](../SearchField.Consumer/README.md).
Type a new query in **Shipping** and check that **Orders** keeps its own
text. Follow `SearchField.ComponentRegistration` in
[SearchFieldForm.cs](../SearchField.Consumer/SearchFieldForm.cs) to see
how the host makes the component available to its
[markup](../SearchField.Consumer/SearchFieldForm.html).

The consumer builds this library for you. For the assembly alone, use
`dotnet build samples/SearchField.Library` from the repository root with
the same [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading).

## Reuse the component

[Reuse SearchField in another form](https://tomp502.github.io/Gubb/reuse-search-field.html) shows how a host registers this library component and handles its events through generated controls.
