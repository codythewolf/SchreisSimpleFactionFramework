# Coffer design walkthrough

The Coffer has two separate presentations: the inventory window is C# client UI, and the physical block is a JSON model. Both use the same ledger services. This guide covers presentation changes; it does not change who can access funds or how transactions work.

## Files to edit

Paths below are relative to the production project directory. Edit these sources rather than copies under `bin/`.

| File | Purpose |
|---|---|
| `Client/Coffers/CofferDialogLayout.cs` | Window size, padding, content positions, grid dimensions and footer bounds. |
| `Client/Coffers/GuiDialogCoffer.cs` | UI composition, fonts, buttons, centred page text and click requests. |
| `Economy/Journal/JournalCofferBackend.cs` and `Economy/Coffers/EconomyCoffers.cs` | The journal and legacy server backends provide the title and balance summary. The title is the currency tag followed by ` Coffer`. |
| `assets/schreissimplefactionframework/blocktypes/coffer.json` | Block class, model/texture references, physical properties, collision and selection boxes. |
| `Art/Coffer_WIP.json` | The original Vintage Story Model Creator project. |
| `assets/schreissimplefactionframework/shapes/block/coffer.json` | The in-game model, texture coordinates and lid animation. |
| `assets/schreissimplefactionframework/textures/block/coffer.png` | The packaged Coffer texture. |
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

This resolves to the in-game shape. `CofferBase` carries the two handles and `CofferLid`. `CofferLatch` is a child of the lid and follows its motion. The `lidopen` clip rotates the lid around its local X axis from 0° at frame 0 to −70° at frame 12. The clip holds when fully open and rewinds from its current frame when the inventory session ends. Nearby clients receive the lid state from the server.

Face UVs select part of the packaged texture through `#coffer-texturedraftv1`. The in-game shape and block type both resolve that alias to `schreissimplefactionframework:block/coffer`. When exporting a revision from Model Creator, retain that asset path in the in-game JSON.

The collision and selection box is defined in the block type in fractions of one block. It follows the closed model's footprint and stays fixed during the lid motion. When changing the model's dimensions, account for the base rotation before dividing its outer coordinates by 16.

## Build and review loop

1. Stop the running debug game before rebuilding its loaded DLL.
2. Edit the source layout or JSON model files.
3. Build the project; its asset-copy rule puts model/texture definitions in the mod output.
4. Launch the debug game, place or inspect a Coffer, and open its window.
5. Check the texture, lid travel and how the latch follows the lid. Close the window before the lid finishes opening and check that it reverses cleanly. Check the title, close button, padding, grid edges and footer alignment at your normal GUI scale.
6. After presentation changes, briefly deposit/withdraw a stack and verify that the balance still updates.

The automated bounds tests check geometric relationships, and server tests check transactions and message parsing. They do not replace the final rendered check in your game. A screenshot of the resulting window is useful for the next design iteration.
