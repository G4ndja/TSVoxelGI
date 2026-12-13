# TSVoxelGIprototipe

> **Vibecoded**

## English

Experimental client-side **Voxel-DDGI** global illumination prototype for TaleSpire (DirectX 11).

Replaces TaleSpire's flat uniform ambient fill with real-time world-space bounce lighting and sky occlusion. Rooms remain genuinely dark even when roofs are sliced off with the board cut tool, while sunlight, torches, and dynamic lights bounce naturally off walls, floors, and ceilings.

### Features
- **True Indoor Occlusion**: Hidden roof tiles still block outdoor sky and sunlight, leaving interiors dark except near windows, doorways, and light sources.
- **Multi-Bounce Colored Light**: Bounces sunlight, skylight, native TaleSpire torches/braziers, and custom `TSDynamicLights` point/spot lights across nearby surfaces.
- **Noise-Free World-Space Probes**: Accumulates indirect lighting in world space without screen-space SVGF ghosting or blur.
- **Built for Suite Compatibility**: Designed to coexist cleanly alongside `TSCustomLut`, `TSDynamicLights`, `TSDynamicFoV`, and `TSDynamicWeather-Effects`.
- **Prototype Debug Controls**: Includes instant `Hold: Before` comparison, `GI Only` and `Voxels` debug views, and a bilingual `EN / RU` UI.

### Controls
- **`F8`** (or the **Voxel GI** icon on TaleSpire's right-side dock) — Open or close the `TSVoxelGI Prototype` menu (rebindable via your mod manager's Config editor).
- **`Esc`** — Close the menu.
- **Right-Click on any slider** — Reset that slider to its default value.

### Installation
- Install via **Gale** or **r2modman** by importing the `.zip` archive from Releases.

---

## Русский

Экспериментальный клиентский прототип глобального освещения **Voxel-DDGI** для TaleSpire (DirectX 11).

Заменяет плоский равномерный ambient-свет TaleSpire на реальное мировое переотражённое освещение и честное перекрытие неба. Помещения остаются по-настоящему тёмными даже при срезанной крыше, а солнечный свет, факелы и динамические источники естественно отражаются от стен, полов и потолков.

### Возможности
- **Честное затемнение помещений**: крыши, скрытые срезом высоты, продолжают перекрывать небо и солнце, оставляя интерьеры тёмными везде, кроме окон, проёмов и источников света.
- **Цветные мульти-отскоки**: переотражает свет солнца, неба, встроенных факелов/жаровен TaleSpire и кастомных источников из `TSDynamicLights`.
- **Чистая картинка без SVGF-шума**: свет накапливается в мировых пробах без шлейфов и мыла при вращении камеры.
- **Совместимость с другими модами**: рассчитан на совместную работу с `TSCustomLut`, `TSDynamicLights`, `TSDynamicFoV` и `TSDynamicWeather-Effects`.
- **Инструменты прототипа**: кнопка сравнения `Удерж.: До`, режимы отладки `Только GI` и `Воксели`, двуязычный интерфейс `EN / RU`.

### Управление
- **`F8`** (или иконка **Воксельный GI** на правой боковой панели TaleSpire) — Открыть / закрыть окно `TSVoxelGI Prototype` (клавиша переназначается в Config editor менеджера модов).
- **`Esc`** — Закрыть окно.
- **ПКМ по любому ползунку** — Сбросить параметр на значение по умолчанию.

### Установка
- Установите через **Gale** или **r2modman**, импортировав `.zip`-архив из раздела Releases.

---

## Credits & License

- Built-in `"Installed Mods:"` registration and modding flag support adapted from [SetInjectionFlag](https://github.com/TaleSpire-Modding/SetInjectionFlag) (`Barry Coding`, `HolloFox`, MIT).
- Algorithms adapted from Dynamic Diffuse Global Illumination (*Majercik et al.*, JCGT 2019/2021), Octahedral Unit Vector Encoding (*Cigolle et al.*, JCGT 2014), 3D DDA (*Amanatides & Woo*, 1987), and 3-Axis GPU Voxelization (*Crassin & Green*, 2012).
- Full notices: [THIRD-PARTY-NOTICES.md](https://github.com/G4ndja/TSVoxelGIprototipe/blob/main/THIRD-PARTY-NOTICES.md).
- Licensed under the [MIT License](https://github.com/G4ndja/TSVoxelGIprototipe/blob/main/LICENSE).
