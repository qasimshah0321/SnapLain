# `.snag` file format (Snagit 13) — observed

Derived from one sample (`Documents\Snagit\EditorOverview.snag`, 40,984 B, written by
SoftwareVersion 13.0.0.5262). One sample only: element/attribute coverage is partial.
Reader: `snag_dump.py` (stdlib-only CFB walker).

## Container

| Offset | Size | Content |
|---|---|---|
| 0 | 8 | Magic `CB 54 53 43 53 4E 41 47` (`\xCB` + `TSCSNAG`) |
| 8 | 16 | GUID `4ee50d9a-8e1b-4476-916c-be6d02c02d87` (constant? — **U**, need a 2nd sample) |
| 24 | … | OLE/CFB compound file (`D0 CF 11 E0 A1 B1 1A E1`), v3, 512-B sectors |

## Stream tree

```
/Index                        UTF-8 XML: <Index><FrameList><Frame Name='Frame0'/></FrameList></Index>
/Frame0/Document              UTF-8 XML: vector object model (below)
/Frame0/Image                 PNG: base raster (background capture)
/Frame0/ImageStorage/Image_N.png        PNG: raster payload for object N
/Frame0/ClipRegionData/ClipRegionData_N.png   Win32 RGNDATA (not PNG despite name)
/Frame0/SelectionData/SelectionData_N.png     u8 shape + RECT(i32 l,t,r,b) (not PNG)
```

Multiple frames (`Frame1`…) presumably hold multi-page/animated captures (**I**).

## Document XML

Root `<Document>` attributes: `CanvasColor` (COLORREF), `SoftwareVersion`,
`StepToolSequence{Numeric,UppercaseLetter,LowercaseLetter}` (next step-tool counters),
`ViewBoxX/Y/Width/Height`.

Child elements are drawn in document order (z-order, bottom first — **I**):

- `<CropRegion X1 Y1 Width Height angle Ratio BackColor Flatten UseTransparency AutoExpandCanvas Source RegionData SelectionData/>`
  — a floating raster object; `Source`/`RegionData`/`SelectionData` name the streams above.
- `<Line X1 Y1 X2 Y2 CX1 CY1 CX2 CY2 StrokeWidth Stroke LineType=Bezier|… LineStyle=Solid|… StartCap EndCap=ArrowEquilateral|Round|… StartCapWidth EndCapWidth Vector Arrow AutoExpandCanvas/>`
  — arrows are Lines with `Arrow='true'`; `CX*/CY*` are cubic Bézier control points.
- `<Callout X1 Y1 X2 Y2 angle CalloutStyle CalloutType=Balloon6|… Data Stroke Fill Width TextPadding TextOnly FitToWidth>`
  — `Data` is the outline as point pairs normalised to 0..1000 of the box.
  - child `<Dropshadow Color Blur Opacity OffsetX OffsetY/>`
  - child `<Text X1 Y1 Width Height Text TextColor TextAlign>` — `Text` is RTF with literal
    `{carriagereturn}{linefeed}` tokens substituted for CR/LF; box coords in 0..1000 callout space.

Value encodings: colours are Win32 COLORREF ints (`0x00BBGGRR`; `-1` = none/transparent);
floats use `%f` formatting; booleans are `'true'/'false'`.

## Pixora decision

Pixora uses its own format (`.pixora` = ZIP + `document.json` + PNG assets). A read-only
`.snag` importer can be added later from this spec.
