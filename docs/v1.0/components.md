# Basic components

Use these objects inside the `components` array in a [surface message](protocol.md).
Each example is one definition, not a complete surface. Supply the referenced
children separately. Use `root` for the top definition. The property lists
follow the [pinned Basic catalog](README.md#scope). An asterisk marks a
required property. A dynamic value accepts a literal, a binding or a call
with the right result type. See [data and actions](data-and-actions.md).

## Shared properties

Every definition needs a string `id` and the exact `component` name.
An optional `@catalogId` selects a catalog instead of the surface default.
`@metadata.extensions` holds extension data, not executable instructions.
A numeric `weight` describes a share of the parent's remaining space.
For example, weights 1 and 2 split that space one third to two thirds.

Use `@accessibility` for a dynamic `label`, `description` or Boolean `hidden`.
Set `live` to `off` (default), `polite` or `assertive`. Test the accessible
name after a model update, not just the initial visible text. Check focus
order, keyboard operation and high contrast on the mounted controls.
The interactive components also accept `@checks`, an array of
[validation rules](data-and-actions.md#validation).

`Child` means a component ID. `ChildList` accepts an ordered ID array or
a template such as `{"componentId":"item","path":"/items"}`. In either
case, the parent references definitions, not embedded controls.

## Display and media

The URLs below illustrate the wire format. The default host blocks remote
media. Use approved fixtures for [media tests](architecture.md#media).

### Text

- `text`\*: DynamicString.
- `variant`: `caption`, `body` (default `body`).

```json
{"id":"text","component":"Text","text":{"@path":"/name"},"variant":"caption"}
```

Use a wrapping TextBlock for plain text and safe Markdown inlines. Change the bound text without replacing the control. Never execute embedded HTML.

### Image

- `url`\*: DynamicString.
- `description`: DynamicString.
- `fit`: `contain`, `cover`, `fill`, `none`, `scaleDown` (default `fill`).
- `variant`: `icon`, `avatar`, `smallFeature`, `mediumFeature`, `largeFeature`, `header` (default `mediumFeature`).

```json
{"id":"image","component":"Image","url":"https://example.org/map.png","description":"Route map","fit":"contain"}
```

The variant sets the frame. The fit controls scaling, even on a header.
Use `contain` to show the whole map or `cover` to crop it to the frame.
Use `scaleDown` to shrink a large image without enlarging a small one.
Update the accessible description with the source. A late download must not replace a newer image.

### Icon

- `name`\*: icon name, binding or SVG path object.

```json
{"id":"icon","component":"Icon","name":"add","@accessibility":{"label":"Add item"}}
```

Use the native glyph map for named icons. The schema also permits a dynamic name or an object with dynamic `svgPath`. Test the fallback for an unmapped glyph independently of the label.

### Video

- `url`\*: DynamicString.
- `posterUrl`: DynamicString.

```json
{"id":"video","component":"Video","url":"https://example.org/clip.mp4","posterUrl":"https://example.org/poster.png"}
```

Use a native media player. Apply image policy to the poster and playback policy to the stream. Stop and release the old player on replacement.

### AudioPlayer

- `url`\*: DynamicString.
- `description`: DynamicString.

```json
{"id":"audioplayer","component":"AudioPlayer","url":"https://example.org/voice.mp3","description":"Instructions"}
```

Pair native playback with a caption. Start with an empty description, supply one later and check that the caption appears. Deletion must stop playback.

## Layout and navigation

`justify` controls the main axis. `align` controls the cross axis. Stretch
changes size, while the space options distribute free space between slots.

### Row

- `children`\*: ChildList.
- `justify`: `center`, `end`, `spaceAround`, `spaceBetween`, `spaceEvenly`, `start`, `stretch` (default `start`).
- `align`: `start`, `center`, `end`, `stretch` (default `stretch`).

```json
{"id":"row","component":"Row","children":["left","right"],"justify":"spaceBetween"}
```

Arrange children horizontally. Use Grid columns for weighted slots. Check main-axis spacing after a child collapses and cross-axis alignment after resizing.

### Column

- `children`\*: ChildList.
- `justify`: `start`, `center`, `end`, `spaceBetween`, `spaceAround`, `spaceEvenly`, `stretch` (default `start`).
- `align`: `center`, `end`, `start`, `stretch` (default `stretch`).

```json
{"id":"column","component":"Column","children":["heading","editor","save"]}
```

Stack children vertically. Use Grid rows to divide bounded height. Do not insert a spacer for a collapsed child. Check tab order against definition order.

### List

- `children`\*: ChildList.
- `direction`: `vertical`, `horizontal` (default `vertical`).
- `align`: `start`, `center`, `end`, `stretch` (default `stretch`).

```json
{"id":"list","component":"List","children":{"componentId":"item","path":"/items"}}
```

Basic List uses a scrolling StackPanel. Each admitted row keeps its own view
and binding scope, including offscreen rows. Budget for the whole list when
choosing a page size. Verify that editing one row after scrolling away and
back leaves other rows unchanged.

### Card

- `child`\*: Child.

```json
{"id":"card","component":"Card","child":"details"}
```

Place one child in a Border with native resources. If the child arrives late, fill the reserved slot once. Replacing the child must release the previous view.

### Tabs

- `tabs`\*: array.

```json
{"id":"tabs","component":"Tabs","tabs":[{"title":"Summary","child":"summary"},{"title":"Details","child":"details"}]}
```

Supply at least one tab. Each needs a dynamic string `title` and a `child` ID. Update a title without duplicating the page. Verify keyboard selection and cleanup when a tab disappears.

### Modal

- `trigger`\*: Child.
- `content`\*: Child.

```json
{"id":"modal","component":"Modal","trigger":"open","content":"details"}
```

Mount the trigger and present content in a ContentDialog. Check dismissal, focus return and deletion while open. A closed dialog must not retain live content handlers.

### Divider

- `axis`: `horizontal`, `vertical` (default `horizontal`).

```json
{"id":"divider","component":"Divider","axis":"vertical"}
```

Draw a themed line. Verify thickness and contrast in both orientations. A separator must not interrupt keyboard navigation.

## Interaction

Bind editable values with `@path`. A literal or computed value does not
identify a write destination. Test each editor with both an external update
and a user edit.

### Button

- `child`\*: Child.
- `variant`: `default`, `primary`, `borderless` (default `default`).
- `action`\*: Action.

```json
{"id":"button","component":"Button","child":"caption","variant":"primary","action":{"event":{"name":"save"}}}
```

Place the child in a Button. Choose either an event or a function call. Verify failed checks prevent dispatch and a valid keyboard invocation dispatches once.

### TextField

- `label`\*: DynamicString.
- `value`\*: DynamicString.
- `placeholder`: DynamicString.
- `variant`: `longText`, `number`, `shortText`, `obscured` (default `shortText`).

```json
{"id":"textfield","component":"TextField","label":"Name","value":{"@path":"/name"},"placeholder":"Full name"}
```

WinUI uses a TextBox, or a PasswordBox for `obscured`. Masking does not
grant permission to send a secret.

The `number` variant requests a numeric keyboard. It does not filter edits
or convert them to numbers. The model gets strings, including `-`, `-1.`,
invalid text and the empty string. Enter does not parse the value. Web
uses a number input and Flutter filters replacements. Do not rely on every
client accepting the same edits. To enforce a range, put a `numeric` check
with at least one bound on the action that submits the value:

```json
{"condition":{"@call":"numeric","args":{"value":{"@path":"/amount"},"min":0}},"message":"Enter a nonnegative amount."}
```

### CheckBox

- `label`\*: DynamicString.
- `value`\*: DynamicBoolean.

```json
{"id":"checkbox","component":"CheckBox","label":"Subscribe","value":{"@path":"/subscribe"}}
```

Bind a CheckBox to a Boolean. One toggle writes once. A data update changes the check state without producing a second edit.

### ChoicePicker

- `label`: DynamicString.
- `variant`: `multipleSelection`, `mutuallyExclusive` (default `mutuallyExclusive`).
- `options`\*: array.
- `value`\*: DynamicStringList.
- `displayStyle`: `checkbox`, `chips` (default `checkbox`).
- `filterable`: boolean (default `false`).

```json
{"id":"choicepicker","component":"ChoicePicker","label":"Size","options":[{"label":"Small","value":"s"},{"label":"Large","value":"l"}],"value":{"@path":"/sizes"}}
```

Each option needs a dynamic string `label` and a stable string `value`. The default style uses a group of radio buttons for a single choice and a selection list for multiple choices. The radio group takes its accessible name from `@accessibility.label` or the visible group label. Both variants also support chips. Write an array even for a single choice. Test filtering, deselection and empty arrays.

### Slider

- `label`: DynamicString.
- `min`: number (default `0`).
- `max`\*: number.
- `value`\*: DynamicNumber.
- `steps`: integer.

```json
{"id":"slider","component":"Slider","min":10,"max":30,"steps":4,"value":{"@path":"/level"},"label":"Level"}
```

Use a Slider. `steps` is a positive interval count, not a frequency. Right from 10 must produce 15 once. A producer update to 30 must not dispatch an edit.

### DateTimeInput

- `value`\*: DynamicString.
- `enableDate`: boolean (default `false`).
- `enableTime`: boolean (default `false`).
- `min`: DynamicString.
- `max`: DynamicString.
- `label`: DynamicString.

```json
{"id":"datetimeinput","component":"DateTimeInput","enableDate":true,"label":"Arrival","value":{"@path":"/arrival"},"min":"2026-01-01"}
```

Use CalendarDatePicker, TimePicker or both. Match ISO date, time or date-time bounds to the enabled fields. Check both endpoints and round-trip combined values without shifting the local date.
