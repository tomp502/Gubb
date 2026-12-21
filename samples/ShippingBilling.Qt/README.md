# Shipping and billing with Qt form files

The application uses `Form.ui` and its `Address.ui` component twice. The
compiler expands each `gubbSource` placement into a separate Gubb instance,
and `gubbBindModel` attaches the shipping and billing address objects. The
order summary reads both addresses through the shared model. The app uses
Gubb controls and Gubb CSS; it has no Qt runtime dependency.

For a source build, the project reads `Form.ui`, `Address.ui` and `Form.css`
from `../Shared/ShippingBilling`. For a package-only copy, place those three
files and `ShippingBillingModels.cs` beside the project file. Keep the
`gubbSource` path in `Form.ui` relative to that file. The Qt compiler tracks
`.ui` inputs in the authoring directory, so editing `Address.ui` rebuilds the
compiled form even when the primary `Form.ui` file is unchanged.
