# 墨阅 Logo

使用内置 image_gen 生成的新应用标识。以墨绿色圆角方块、暖白打开的书页和 M 形留白构成图形，与应用的阅读与编辑用途相呼应。

- `inkstone-logo.png`：保留生成结果原始透明通道，1254 × 1254 像素。
- `inkstone-logo-256.png`：程序界面和安装窗口使用的轻量尺寸。
- `inkstone.ico`：由原始 PNG 转为 Windows 图标，包含 16、24、32、48、64、128、256 像素尺寸。
- 图像未进行创意性后期修改；图标由 `scripts/build-brand-assets.ps1` 做格式转换和缩放。

## 生成提示词

```text
Use case: logo-brand. Asset type: final application logo / Windows desktop app icon for 墨阅 Markdown (Inkstone), a calm, polished Chinese Markdown reader and editor. Create ONE original refined app icon, not a contact sheet or mockup. A smooth deep jade / ink-green rounded-square tile, with a beautiful warm ivory abstract open book / folded page monogram that subtly suggests the letter M and a bookmark or nib through negative space. Restrained elegant geometry, balanced slightly sculpted forms with a very subtle premium tonal gradient; strong silhouette that remains recognizable at 24 pixels. Match the application's existing jade green (#147D70) and deep forest (#193F34) palette. Center the mark with generous consistent internal padding. Square front view, no perspective, no ground shadow outside the tile. The rounded square occupies approximately 88 percent of a square canvas, with actual transparent alpha outside its corners. No lettering, no Chinese text, no slogan, no watermark, no decorative scenery, no multiple options. Production-ready crisp edges and visual balance.
```
