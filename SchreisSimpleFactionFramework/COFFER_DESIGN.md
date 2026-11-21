# Coffer design walkthrough

The Coffer has two separate presentations: the inventory window is C# client UI, and the physical block is a JSON model. Both use the same ledger services. This guide covers presentation changes; it does not change who can access funds or how transactions work.

## Files to edit

Paths below are relative to the production project directory. Edit these sources rather than copies under `bin/`.

| File | Purpose |
|---|---|
| `Client/Coffers/CofferDialogLayout.cs` | Window size, padding, content positions, grid dimensions and footer bounds. |
| `Client/Coffers/GuiDialogCoffer.cs` | UI composition, fonts, buttons, centred page text and click requests. |
| `Economy/Coffers/EconomyCoffers.cs` | Server-provided title and balance summary; currently the title is the currency tag followed by ` Coffer`. |
| `assets/schreissimplefactionframework/blocktypes/coffer.json` | Block class, model/texture references, physical properties, collision and selection boxes. |
| `assets/schreissimplefactionframework/shapes/block/coffer.json` | The body's and lid's cuboids, faces and texture coordinates. |
| `assets/schreissimplefactionframework/lang/en.json` | The block's displayed item name. |

## How the window is arranged

The outer frame has an explicit width and height. The background fills that frame, and the native title bar uses its full width. The title text and close/menu controls are drawn by the native title-bar element. All other controls are children of an inset content area below the title bar:

```text
Frame
  Background: fills the frame
  Title bar: full frame width, native title-bar height
  Content: inset by Padding; begins below the title bar
    Balance summary
    Inventory grid
    Footer: Previous | centred page label | Next
```

The earlier version used the content area's bounds for the background while the title bar used the larger dialog bounds. That mismatch left the bar wider than the body. Padding also belonged to the wrong level. The updated layout defines those relationships explicitly.

`ElementBounds.Fixed(x, y, width, height)` gives an element a rectangle in GUI units. Its position is relative to its parent. For example, the grid's X=0 starts at the content area's left edge, which already has the outer padding applied. Vintage Story applies GUI scaling; do not multiply these fixed coordinates by GUI scale yourself.

`ElementBounds.Fill` makes the background follow its parent frame. `ElementStdBounds.TitleBar()` supplies the native title-bar dimensions. `ElementStdBounds.SlotGrid(...)` calculates the grid's dimensions using native slot size and spacing. `GuiComposer.BeginChildElements(content)` makes subsequent controls children of the padded content area.

## First layout edits

The presentation constants are grouped near the top of `Client/Coffers/CofferDialogLayout.cs`:

| Setting | Current value | Effect |
|---|---|---|
| `Padding` | 20 | Space between the frame and the content on each side, and below the title bar. |
| `SummaryHeight` | 25 | Space reserved for the balance summary. |
| `SectionGap` | 12 | Space between the summary/grid/footer sections. |
| `ButtonWidth`, `ButtonHeight` | 100, 25 | Previous/Next button dimensions. |
| `PageLabelWidth` | 140 | Width of the centred page-label area. |
| `Columns`, `Rows` | 9, 6 | Arrangement of the 54 displayed slots. |

A good first exercise is changing `Padding` from 20 to 28. The frame size is derived from the grid, padding and title-bar height, so the window grows while the grid keeps its native slot dimensions. Build, reopen the game and compare the result. Change one setting at a time.

The page label is centred in two ways: its rectangle is positioned at the centre of the content width, and its font uses `WithOrientation(EnumTextOrientation.Center)`. Moving a text rectangle alone does not centre the text inside it.

The grid currently represents 54 server-defined display slots. Keep `Columns * Rows` equal to 54 for a presentation-only rearrangement, and leave enough footer width for two buttons plus the page label. The layout test checks containment, alignment and footer overlap. Start with padding and gaps before changing the grid arrangement.

Fonts are chosen in `Client/Coffers/GuiDialogCoffer.cs` using `CairoFont.WhiteSmallText()`. Colours, font size and text orientation belong to that font configuration. The balance and page label are dynamic text elements: updates change their text without rebuilding the whole dialog.

## How the block model works

The block type points to the model with:

```json
"shape": { "base": "schreissimplefactionframework:block/coffer" }
```

This resolves to the shape file listed above. The shape contains two named elements: `body` and `lid`. Each is a cuboid with `from` and `to` coordinates. Model coordinates use a 16-unit block:

- Body: `[1, 0, 1]` to `[15, 9, 15]`.
- Lid: `[1, 9, 1]` to `[15, 11, 15]`.
- The full model is 14 units wide/deep and 11 units tall.

A face entry chooses a texture alias, such as `#wood`, and a UV rectangle. UV values describe the part of the texture to map onto that face using the shape's declared texture-coordinate dimensions. They are separate from the cuboid's world position.

The current model reuses the game's oak-plank texture. It has no custom artwork or lid animation. You can change cuboid dimensions by editing `from`/`to`, or add another element for a latch. A later visual-editor workflow can export the same shape structure; we can choose that workflow once you decide the appearance you want.

The collision and selection boxes live in the **block type** file and use fractions of one block. Divide the shape's outer coordinates by 16:

- X/Z: `1/16 = 0.0625` through `15/16 = 0.9375`.
- Y: `0` through `11/16 = 0.6875`.

If you raise the model to 14 units tall, set the corresponding box height to `14/16 = 0.875`. Changing the model alone does not automatically update these boxes. Collision controls physical obstruction; selection controls the region the player targets.

## Build and review loop

1. Stop the running debug game before rebuilding its loaded DLL.
2. Edit the source layout or JSON model files.
3. Build the project; its asset-copy rule puts model/texture definitions in the mod output.
4. Launch the debug game, place or inspect a Coffer, and open its window.
5. Check the title, close button, side/bottom padding, grid edges, footer alignment and your normal GUI scale.
6. After presentation changes, briefly deposit/withdraw a stack and verify that the balance still updates.

The automated bounds tests check geometric relationships, and server tests check transactions and message parsing. They do not replace the final rendered check in your game. A screenshot of the resulting window is useful for the next design iteration.
