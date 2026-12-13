# Changelog

## v0.3.0

### English
- **Photo Mode & Free-Fly GI Fix**: Fixed GI disappearing in TaleSpire Photo Mode (`FreeFlyCameraMode` leaves `ControllerPosition` at `(0, 0, 0)`) by automatically centering the DDGI volume ahead of the camera lens in Photo Mode and Free-Fly.
- **2.8× Larger Coverage Volume**: Enlarged voxel grid to `192×64×192` (`96×32×96 m`) and probe grid to `32×10×32` (`10,240` probes, covering `77.5×22.5×77.5 m` at default `2.5 m` spacing, up to `93 m` at `3.0 m`).
- **Seamless Zero-Pop Scrolling**: Switched to 1-probe toroidal scrolling with a Frame-0 priority raytrace queue (`320` edge probes traced immediately before compositing), wider smoothstep boundary feathering, and un-traced probe gating so new blocks fade in smoothly with zero sudden pop-in.
- **512 Clustered Lights & Fake Flame Neighbor Injection**: Raised board light capacity from `128` to `512` using a fast `8×2×8` spatial cluster grid (eliminating dropped fireplaces/torches on dense tavern and city boards while speeding up ray shading), and allowed bright non-shadow-casting flame/crystal subassets to inject emissive glow onto adjacent solid voxels.

### Русский
- **Исправлен GI в Фоторежиме и Free-Fly**: В фоторежиме TaleSpire `ControllerPosition` возвращал `(0, 0, 0)`, из-за чего объём GI улетал в начало координат. Теперь в фоторежиме и режиме свободной камеры объём автоматически центрируется перед объективом.
- **Увеличен радиус охвата в 2.8 раза**: Воксельная сетка расширена до `192×64×192` (`96×32×96 м`), сетка проб — до `32×10×32` (`10 240` проб, зона `77.5×22.5×77.5 м` при шаге `2.5 м` и до `93 м` при шаге `3.0 м`).
- **Плавное появление новых зон без рывков**: Скролл по 1 пробе + приоритетная очередь трассировки (все 320 новых краевых проб просчитываются в том же кадре до композитинга), мягкий `smoothstep`-фейд границ и пропуск непротрассированных проб полностью убирают резкое «выпрыгивание» блоков при движении камеры.
- **До 512 источников света в кластерах + захват фейкового пламени**: Лимит огней увеличен со `128` до `512` с быстрой пространственной кластеризацией `8×2×8` (на плотных картах больше не выпадают камины и факелы), а яркие эмиссивные меши без теней (пламя/кристаллы) передают свечение ближайшему твёрдому вокселю.

## v0.2.0

### English
- Replaced the broken compute depth binding with a dedicated graphics Pass 4 (`GBUFFER_FEEDBACK`) surface cache: grass, hay, roofs, and snow now inject exact colors (true green grass bounce!), and pre-GI HDR direct/emissive radiance captures fake fireplace/torch flames and hearth glow.
- Improved native TaleSpire light collection (`PlaceableLightManager` exact `ProcessedColorAndIntensity` + active scene `Light` components like `LightFlicker` fireplaces) and increased emitter shadow clearance so fireplaces and wall sconces never self-shadow inside their own voxels.
- Eliminated probe shimmer at high frame rates and `768 probes/frame` via time-normalized hysteresis (`exp(-dt / tau)`), R3 low-discrepancy spherical rotations, RTXGI-style firefly damping, and settled probe relocation locking.
- Changed default hotkey from `F6` (conflicts with TaleSpire Photo Mode) to `F8` (auto-migrated) and added a native right-side dock button matching `TSTerrainGenerator`.
- Fixed an IMGUI `BeginHorizontal` stack imbalance when closing the window with `×` (which could break sibling IMGUI windows like `TSDynamicWeather`), fixed title descender clipping, and restored viewport state after voxelization.

### Русский
- Заменён сломанный compute-захват глубины на графический проход Pass 4 (`GBUFFER_FEEDBACK`): трава, сено, крыши и снег теперь передают точный цвет в воксели (появился честный зелёный отскок от травы!), а кэш прямого/эмиссивного света подхватывает даже фейковое пламя каминов и факелов.
- Улучшен сбор встроенных источников света (`ProcessedColorAndIntensity` из `PlaceableLightManager` + активные `Light` на сцене вроде `LightFlicker` у каминов) и увеличен зазор теневых лучей у эмиттера, чтобы камины и настенные факелы не перекрывали сами себя вокселем.
- Устранён шум/мерцание при высоком FPS и `768 проб/кадр`: добавлены нормализация гистерезиса по реальному времени (`exp(-dt / tau)`), квазислучайные вращения R3, подавление «светлячков» в стиле RTXGI и фиксация релокации после стабилизации пробы.
- Хоткей по умолчанию перенесён с `F6` (конфликтовал с фоторежимом TaleSpire) на `F8` (с автомиграцией) и добавлена кнопка на правую панель TaleSpire в стиле `TSTerrainGenerator`.
- Исправлен дисбаланс IMGUI-стека (`BeginHorizontal`) при закрытии окна кнопкой `×` (мог ломать интерфейс соседних модов вроде `TSDynamicWeather`), исправлена обрезка заголовка окна и добавлено восстановление viewport после вокселизации.

## v0.1.0

### English
- Initial prototype of software Voxel-DDGI global illumination for TaleSpire (DX11).
- Real-time GPU board voxelization including roofs hidden by board cut slices so interiors retain natural darkness.
- World-space irradiance and visibility probe grid with multi-bounce light from the Sun, sky, native torches/props, and `TSDynamicLights`.
- Full compatibility with `TSDynamicFoV`, `TSDynamicLights`, `TSCustomLut`, and `TSDynamicWeather-Effects`.
- Bilingual in-game settings window (`EN` / `RU`, `F6`) with live `Hold: Before` comparison and debug views (`Final`, `GI Only`, `Voxels`).

### Русский
- Первый прототип программного глобального освещения Voxel-DDGI для TaleSpire (DX11).
- GPU-вокселизация доски с учётом крыш, скрытых срезом высоты, для честного затемнения интерьеров.
- Сетка мировых irradiance-проб с мульти-отскоками от солнца, неба, встроенных факелов/пропов и источников `TSDynamicLights`.
- Полная совместимость с `TSDynamicFoV`, `TSDynamicLights`, `TSCustomLut` и `TSDynamicWeather-Effects`.
- Двуязычное окно настроек (`EN` / `RU`, `F6`) с кнопкой сравнения `Удерж.: До` и режимами отладки (`Итог`, `Только GI`, `Воксели`).
