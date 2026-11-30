# Changelog

## Unreleased

### Designer

- Reorganised the workspace into Toolbox and Files tabs, a preview canvas, source editor, document tree and Properties panel.
- Separated the form preview from its surrounding canvas, with clearer panel boundaries and preview frame controls.
- Improved splitter responsiveness by reducing repeated style and layout work and reusing unchanged preview drawing data.
- Improved HTML and CSS syntax colours, including separate tag, attribute and value colours and CSS highlighting inside HTML style blocks.
- Added source-editor scrollbars and improved Properties spacing.

### Controls and fixes

- Updated the Gubb theme's scrollbars with a quieter rail and clearer hover and drag states. Scrollbars hide when scrolling is unnecessary.
- Corrected scrollbar behaviour for bound TreeView controls.
- Replaced built-in CSS regex matching with bounded lexical matching to address first-use highlighting timeouts. Custom highlighting profiles retain regex matching.
- Fixed Combined Themes gallery paint and nested slider layout errors.

### Documentation and coverage

- Updated the Designer documentation and Calculator workspace screenshot.
- Expanded automated coverage for Designer editing, preview reuse, highlighting, controls and rendering.
