# Changelog

## v0.6.5

### English

- New window. Buttons travel when you press them, sliders are twice as long and stop lightly at their default.
- A double click, a right click or the arrow resets a slider. The mouse wheel moves it by one step, Shift makes dragging slower.
- Debug views and quality settings moved into two folds at the bottom.
- Fewer settings: the light radius now follows from the probe spacing, and the flicker check is gone.
- Esc closes the window without opening the game menu.
- The window grows with the screen, so it stays readable in 4K.

### Русский

- Новое окно. Кнопки проседают при нажатии, ползунки стали вдвое длиннее и слегка цепляются за стандартное значение.
- Двойной щелчок, правая кнопка или стрелка возвращают ползунок на место. Колесо мыши двигает его на один шаг, с Shift он идёт медленнее.
- Отладочные виды и настройки качества убраны в два раскрывающихся раздела внизу.
- Меньше настроек: радиус света теперь зависит от шага проб, а проверки мерцания больше нет.
- Esc закрывает окно и не открывает меню игры.
- Окно растёт вместе с экраном, поэтому читается и в 4K.

## v0.6.4

### English

- Photo mode looks the same as the normal view. Before, floors under a cut-away roof lost their light there. The free camera and the map view work too.

### Русский

- В фоторежиме картинка теперь такая же, как в обычном виде. Раньше пол под срезанной крышей терял там свет. Свободная камера и вид карты сверху тоже работают.

## v0.6.3

### English

- Boards with hundreds of torches get all of their bounced light. Before, up to a quarter of it was missing in crowded places.
- Torches and the sun bounce more light by default, and the light is finer. If you already have the mod, press Reset All to get the new look.
- Sliders stop at round values, and Torch Bounce goes up to 5.

### Русский

- На досках с сотнями факелов теперь виден весь отражённый свет. Раньше в людных местах пропадала до четверти.
- Факелы и солнце по умолчанию отражаются сильнее, а сам свет стал детальнее. Если мод уже стоит, нажмите «Сброс всех», чтобы получить новый вид.
- Ползунки встают на круглые значения, а «Отскок факелов» идёт до 5.

## v0.6.2

### English

- No more hard-edged squares of light and shadow around chairs, tree roots and other small things. They also changed shape when the camera turned.

### Русский

- У стульев, корней деревьев и других мелких предметов больше нет квадратных пятен света и тени с резкими краями. Раньше они ещё и меняли форму при повороте камеры.

## v0.6.1

### English

- Floors no longer turn black when you tilt the camera.
- The ground keeps its light when you zoom far out and look down.
- Closed rooms no longer reflect the sky, and it no longer shines through above tall furniture.
- Indoor Darkness replaces the Ambient Replace slider. Rooms without lamps are a little brighter now.
- Free cameras and photo mode light the place they look at, also from high above.

### Русский

- Пол больше не чернеет, когда вы наклоняете камеру.
- Земля не теряет свет, если отдалиться и посмотреть сверху.
- В закрытых комнатах больше не отражается небо, и оно не просвечивает над высокой мебелью.
- Вместо «Замены Ambient» теперь ползунок «Темнота помещений». Комнаты без ламп стали немного светлее.
- Свободная камера и фоторежим освещают то место, на которое смотрят, даже с большой высоты.

## v0.6.0

### English

- The light no longer flickers, wherever you look on the board.
- The mod is now called TSVoxelGI. Remove the old copy first. Light settings start fresh, your hotkey stays.
- Rooms get their real colors right away, even before the camera has seen the walls. Building or opening a door no longer resets them.
- Bounced light now has the same reach and brightness as the torch or sun it comes from. Dark stripes along walls and ceilings are gone.
- New button: Check for flicker. It watches the board for 10 seconds and saves a report.

### Русский

- Свет больше не мерцает, куда бы вы ни смотрели на доске.
- Мод теперь называется TSVoxelGI. Старую копию сначала удалите. Настройки света начинаются с чистого листа, клавиша остаётся прежней.
- Комнаты сразу получают настоящие цвета, даже если камера ещё не видела стен. Стройка и открытые двери их не сбрасывают.
- Отражённый свет теперь такой же дальности и яркости, как факел или солнце, от которых он идёт. Тёмных полос у стен и потолков больше нет.
- Новая кнопка «Проверить мерцание» 10 секунд следит за доской и сохраняет отчёт.

## v0.5.1

### English
- **One-Click GPU Frame Diagnostics Dump (`Dump Diagnostics` button / `Ctrl+Shift+F9`)**: Added an on-demand diagnostics exporter (zero overhead when idle) that saves full HDR-tonemapped PNG captures (`SceneBeforeGI`, `Final`, `GIOnly`, `GBuffer0 Albedo`, `Pre-AO vs Post-AO vs SSAO`, `Specular & Smoothness`, `ShadingNormal`, `GeoNormal`, `AmbientBeforeRefl`, `Confidence`, `Voxels`), horizontal & vertical voxel cross-sections with probe & SurfaceLight overlays, a `3×3×3` local probe irradiance/distance atlas sheet, exact float32 `telemetry.json` (camera, sun, ambient, lights, pixel probes at cursor/center/3×3 grid, and 27 local probes), plus a lightweight 60-frame `flicker_trace.json` tracking the 8 probes surrounding the target point. Saves persistently under `BepInEx/config/TSVoxelGIprototipe_Dumps/<timestamp>/` and copies the folder path to the clipboard.

### Русский
- **Дамп диагностики GPU-кадра в один клик (кнопка «Дамп диагностики» / `Ctrl+Shift+F9`)**: Добавлен инструмент диагностики по запросу (нулевая нагрузка в обычном режиме), который сохраняет PNG-снимки всех буферов (`SceneBeforeGI`, `Final`, `GIOnly`, `GBuffer0 Albedo`, `Pre-AO / Post-AO / SSAO`, `Specular & Smoothness`, `ShadingNormal`, `GeoNormal`, `AmbientBeforeRefl`, `Confidence`, `Voxels`), горизонтальные и вертикальные срезы вокселей с наложением проб и `SurfaceLight`, контакт-лист локальных проб `3×3×3` (irradiance + distance), точный `telemetry.json` во float32 (камера, солнце, ambient, источники света, замеры пикселей под курсором / в центре / по сетке 3×3 и 27 ближайших проб), а также 60-кадровую трассу мерцания `flicker_trace.json` для 8 проб вокруг целевой точки. Дампы сохраняются в `BepInEx/config/TSVoxelGIprototipe_Dumps/<timestamp>/`, а путь к папке автоматически копируется в буфер обмена.

## v0.5.0

### English
- **True Soft Diffuse GI (Fixed Glossy Relief & Normal-Map Artifacts)**: Separated flat depth-reconstructed geometric normals (for surface biasing, visibility, and voxel face lookup) from per-pixel normal maps (used strictly for directional irradiance lookup), eliminating glossy yellow/black streaks on plaster walls, wood grain, and stone mortar.
- **Unified Smooth Probe Blending & Spacing-Aware Bias**: Replaced dual linear/perceptual switching and per-voxel plane clipping with a unified RTXGI perceptual blend and spacing-proportional default biases (auto-migrated), removing blocky discontinuities, pitch-black pillar caps, and grazing mortar cracks while preserving solid wall-leak protection and reducing VRAM usage.
- **Seamless Sunlit Roads, Floors & Hollow-Cavity Filtering**: Added vertical voxel seam alignment, visual-mesh voxelization fallback, half-cell probe grid centering, and enclosed hollow-cavity probe deactivation so flat cobblestone roads and terrain tiles stay smoothly lit without black holes or missing tiles.
- **Faster Visible-Area Convergence & Stable Shadows**: Added focus-core round-robin probe scheduling so visible probes near the camera refresh much faster at `1.0 m` spacing with zero extra GPU cost, along with stabilized distance history and perceptual firefly suppression.
- **Cleaner Screen-Space Surface Cache & `Geo Normal` Debug View**: Prevented dark/glossy pixels from erasing bright emissive or diffuse surface-cache entries, eliminated `TorchBounce` slider cross-talk on unattributed surfaces, and replaced the `Bias` debug view with `Geo Normal` (`Гео-нормаль`).

### Русский
- **Настоящий мягкий диффузный GI (исправлен глянцевый рельеф и артефакты карт нормалей)**: Плоские геометрические нормали из буфера глубины (для смещения выборки, видимости и привязки граней вокселей) отделены от детальных карт нормалей (используются только при чтении освещённости) — это полностью убрало глянцевые жёлто-чёрные разводы на штукатурке, древесине и каменной кладке.
- **Единое плавное смешивание проб и адаптивное смещение**: Двойное переключение режимов смешивания и повоксельная отсечка плоскостей заменены единым перцептивным смешиванием в стиле RTXGI и пропорциональными шагу базовыми смещениями (с автомиграцией) — исчезли резкие ступеньки, чёрные верхушки колонн и тёмные швы на стенах при сохранении защиты от протечек и снижении расхода видеопамяти.
- **Ровные освещённые дороги, полы и защита от полых полостей**: Добавлено вертикальное выравнивание швов воксельной сетки, приоритет визуального меша при вокселизации, полуячеечное центрирование проб и отключение проб внутри замкнутых полостей — мощёные дороги и плитки больше не покрываются чёрными провалами и пропусками.
- **Быстрое обновление видимой области и стабильные тени**: Добавлено приоритетное планирование проб вокруг центра камеры (видимые пробы обновляются в разы быстрее при шаге `1.0 м` без роста нагрузки на GPU), усилена стабильность истории расстояний и возвращено подавление «светлячков».
- **Улучшенный экранный кэш поверхностей и режим отладки `Гео-нормаль`**: Тёмные и глянцевые пиксели больше не затирают яркие поверхности в кэше, устранено влияние ползунка `Отскок огня` на посторонний свет, а режим отладки `Смещение` заменён на `Гео-нормаль`.

## v0.4.7

### English

- Fixed missing light where a thin object and the visible floor share a voxel. Nearby probes on the visible side can now fill gaps in coverage.
- Preserved more light when blending bright and dark probes in open areas. Kept the more conservative blend near obstacles.
- Restored directional HDR feedback for light bouncing off surfaces. The mod measures direct light after accounting for environment reflections, limits glossy highlights and reads emission separately. An observation contributes only to its recorded face and expires off screen.
- Added GPU checks for rows of low props at 1 m and 2 m spacing, sealed rooms, colored wall bounce, Final output and the Unity deferred camera.

### Русский

- Исправлены провалы освещения там, где тонкий объект и видимый пол попадали в один воксель. Недостающие данные восполняют ближайшие пробы с видимой стороны поверхности.
- При смешивании светлых и тёмных проб на открытых участках сохраняется больше света. Вблизи препятствий действует более строгая защита от засветки.
- Возвращён вклад освещённых поверхностей в HDR. Мод отделяет отражения окружения от прямого света, ограничивает глянцевые блики и отдельно учитывает свечение материала. Замер действует только со стороны освещённой грани и затухает после её ухода из кадра.
- Добавлены проверки на видеокарте для рядов низких объектов с шагом проб 1 и 2 м, закрытой комнаты, цветного света от стены, итоговой картинки и отложенного рендеринга Unity.

## v0.4.6

### English

- Fixed sharp jumps in indirect lighting where sloped surfaces cross voxel boundaries. Missing or trapped probes now preserve the original ambient light.
- Limited screen feedback to diffuse color. Removed reflection-driven lighting through thin walls and made competing color samples deterministic.
- Extended shadow traversal to distant blockers and restored native spotlight cones.
- Updated light and distance history using time since each probe was last traced. Board edits invalidate nearby probes and moving the camera leaves part of the update budget for existing lighting.
- Retried streamed geometry, added a smaller grid fallback, released idle GPU resources and added Confidence and Bias views. The footer reports the active grid and estimated refresh cycle.
- Added Direct3D 11 regression checks to the shader build.

### Русский

- Исправлены скачки освещения на наклонных поверхностях у границ вокселей. При отсутствии пригодных проб сохраняется исходный фоновый свет.
- Кэш экрана теперь уточняет только цвет материала. Блики перестали освещать обратную сторону стены. Результат выбора цвета больше не зависит от порядка записи пикселей.
- Исправлена проверка дальних преград на пути света и восстановлен конус штатных прожекторов TaleSpire.
- История света и расстояний учитывает время с последнего замера каждой пробы. Правки карты сбрасывают историю рядом с изменённой геометрией. При движении камеры часть бюджета сохраняется для уже видимой области.
- Добавлены повторная загрузка геометрии, резервная сетка меньшего размера, освобождение видеопамяти при простое и режимы «Доверие к GI» и «Смещение». В окне видны размер сетки и длительность цикла.
- Сборка шейдеров запускает проверки на Direct3D 11.

## v0.4.5

### English
- **Fixed Bright Patches & Black Speckles on Tiles, Boulders, and Walls**: Reworked surface bias clamping to early-out in open air and march strictly forward from the surface, eliminating bright glowing patches on hollow desert/terrace tiles and black voxel speckles on rocks and castle walls while keeping smooth ground-bounce undersides on pumpkins and rounded props.
- **Snapped `GI Radius (m)` Slider & Much Taller Vertical Coverage**: Added a dynamic probe grid with a snapped `GI Radius` slider (`16`–`40 m`, default `32 m`, capped at `32 m` for `1.0 m` spacing) and expanded vertical coverage to `21`–`26 m` anchored upward from the play floor — tall castle walls, towers, and multi-story tavern roofs stay fully lit with zero extra steady-state GPU cost.

### Русский
- **Исправлены светлые пятна и чёрные точки на плитках, валунах и стенах**: Ограничение смещения выборки теперь мгновенно завершается в открытом воздухе и проверяет ячейки строго вперёд от поверхности — это полностью убрало светящиеся квадраты на полых плитках пустыни/террас и чёрные вкрапления на камнях и стенах замков, сохранив мягкий отскок снизу на тыквах и округлых пропсах.
- **Ползунок `Радиус GI (м)` и увеличенная высота охвата**: Внедрена динамическая сетка проб с пошаговым ползунком `Радиус GI` (`16`–`40 м`, по умолчанию `32 м`, до `32 м` при шаге `1.0 м`), а вертикальный охват увеличен до `21`–`26 м` со смещением вверх от игрового этажа — высокие стены замков, башни и многоэтажные крыши таверн больше не обрезаются по высоте без дополнительной нагрузки на FPS.

## v0.4.4

### English
- **Soft Contact Lighting on Rounded Props & Undersides**: Prevented probe sampling bias from pushing downward-facing prop surfaces (pumpkins, boulders, furniture undersides) into solid ground or wall voxels, replacing the harsh black underside band with smooth contact occlusion and natural ground bounce.
- **Higher-Precision Sub-2m Probe Spacing (`1.0` / `1.5` / `2.0 m`)**: Replaced coarse `2.5` / `3.0 m` spacing options with finer `1.0 m` (ultra-crisp close-ups & Photo Mode), `1.5 m` (detailed interiors & villages), and `2.0 m` (new default, auto-migrated) presets, with improved probe escape relocation and Free-Fly centering at `1.0 m` spacing.

### Русский
- **Мягкое контактное освещение на округлых пропсах**: Предотвращено проталкивание точки выборки проб сквозь твёрдые воксели пола и стен на нижних гранях объектов (тыквы, валуны, мебель) — резкая чёрная полоса снизу заменена естественным мягким затенением и отскоком от земли.
- **Более точные шаги сетки проб (`1.0` / `1.5` / `2.0 м`)**: Грубые режимы `2.5` и `3.0 м` заменены точными вариантами `1.0 м` (максимальная детализация вблизи и в Фоторежиме), `1.5 м` (детальные интерьеры и деревни) и `2.0 м` (новое значение по умолчанию с автомиграцией), а также улучшена релокация проб и центрирование в режиме свободной камеры при шаге `1.0 м`.

## v0.4.3

### English
- **Preserved Natural Golden Candlelight & Sky Reflections**: Moved ambient capture ahead of deferred reflections so skybox specular sheen is never stripped from wood, food, or metal surfaces, and switched warm direct candle/torch lighting to hue-preserving ambient replacement — wooden tables, bars, and props stay warm golden-amber instead of turning crimson while cool unlit shadows keep full cyan ambient removal.
- **Balanced Fiery-Orange Torch Bounce & Near-Field Candle Glow**: Applied gentle luminance-preserving spectral balancing to local-light and multi-bounce color so wall torches cast rich warm orange GI without red runaway on dark oak, and improved near-field lighting clearance so tabletop candles bounce natural warmth onto nearby chairs, mugs, and props.
- **Flicker-Free Voxel Surface Cache**: Replaced per-tick surface overwrites with smooth temporal accumulation and metallic-surface protection, eliminating the periodic black/grey square flicker visible in the `Voxels` debug view.

### Русский
- **Сохранены естественный золотистый свет свечей и отражения неба**: Захват базового амбиента перенесён до прохода отражений, чтобы с дерева, пропсов и металла не срезались блики неба, а для тёплого прямого света свечей и факелов включено сохранение оттенка при замене амбиента — деревянные столы и барная стойка остаются тёплого золотистого оттенка вместо багрового, при этом в неосвещённых тенях по-прежнему полностью убирается сине-зелёный оттенок.
- **Сбалансированный оранжевый отскок факелов и ближний свет свечей**: Добавлено мягкое энергосберегающее выравнивание спектра для локальных огней и мульти-отскока, чтобы настенные факелы давали живой тёплый оранжевый GI без ухода в багровый на тёмном дубе, а настольные свечи лучше освещали соседние стулья, посуду и пропсы.
- **Устранено мерцание воксельного кэша**: Жёсткая перезапись цветов и света поверхности по тикам заменена плавным временным сглаживанием с защитой металлических поверхностей — в режиме отладки `Воксели` больше нет периодического мерцания чёрных и серых квадратов.

## v0.4.2

### English
- **Exact Per-Pixel Vanilla Ambient Replacement (True Root Fix for Crimson Wood & Candle-Lit Surfaces)**: Captures TaleSpire's exact per-pixel deferred ambient before direct lighting instead of subtracting an analytical estimate. Eliminates green/blue channel clipping on dark wooden tables and floors under torches and candles while keeping self-emissive flames, crystals, and UI rings untouched.
- **Restored True Warm Firelight Bounce**: Removed the interim color-compression workaround now that ambient subtraction is exact — torches, candles, and fireplaces cast rich natural warm orange bounce light while grass and snow retain crisp true-to-albedo bounce.

### Русский
- **Точная попиксельная замена базового амбиента (корневое исправление «багрового дерева»)**: Мод теперь захватывает точный попиксельный амбиент TaleSpire до прохода прямого освещения вместо приближённого вычитания. Это полностью устраняет обрезание зелёного и синего каналов на тёмных деревянных столах и полах под свечами и факелами, сохраняя самосвечение пламени, кристаллов и колец выделения.
- **Возвращён естественный тёплый отскок огня**: Убрано временное смягчение цвета отскоков — теперь при точном вычитании амбиента факелы, свечи и камины дают насыщенный тёплый оранжевый свет, а трава и снег сохраняют чистый естественный цвет отскока.

## v0.4.1

### English
- **True Golden-Amber Wall-Torch GI on Dark Wood**: Upgraded bounce color balancing to hue-symmetric energy-preserving spectral compression and added subtle indirect dielectric/metallic sheen in the final composite — wall torches and sconces now cast warm golden-amber bounce light on dark oak floors instead of crimson-red, while preserving vivid green grass, magical glow, and indirect metal reflections.
- **Version Display in Settings Window**: Added the active mod version (`v0.4.1`) directly in the settings window title bar for easy verification in-game.

### Русский
- **Настоящий золотистый отскок настенных факелов на тёмном дереве**: Балансировка цвета отскоков переведена на симметричное энергосберегающее спектральное смягчение с добавлением мягкого непрямого диэлектрического/металлического блика в итоговом композитинге — настенные факелы и бра теперь дают тёплый золотисто-янтарный отскок на тёмных дубовых полах вместо багрово-красного, сохраняя сочную зелень травы, магическое свечение и отражения на металле.
- **Отображение версии в окне настроек**: Текущая версия мода (`v0.4.1`) теперь отображается прямо в заголовке окна настроек для быстрой проверки в игре.

## v0.4.0

### English
- **Eliminated Wall Light Leaks & Corridor Over-Brightening**: Fixed outdoor sunlight leaking through thin walls and restored proper interior shadowing in narrow corridors surrounded by solid rock.
- **Natural Golden-Amber Torch Bounce on Wood**: Fixed overly crimson/red multi-bounce color saturation under torches and fireplaces on dark wooden floors, restoring warm golden-amber firelight while keeping green grass and colored magical glow vivid.
- **Cardinal Sun & Voxel Raytracing Fixes**: Fixed sun-angle raymarching artifacts and coarse-grid stepping inaccuracies for cleaner bounce lighting and shadows at every sun orientation, plus smoother probe border filtering and linear-space firefly suppression.
- **Instant Probe Relocation & Seamless Camera Scrolling**: Probes trapped inside geometry now relocate into open air before their first trace; surface colors and captured glow persist cleanly across camera movement while stale light stamps expire automatically and specular glints are rejected.
- **Multiplayer `TSDynamicLights` & Live Board Sync**: Added client/player support for synced `TSDynamicLights` in multiplayer, matched spotlight cone falloff, prevented duplicate light counting, and automatically revoxelizes newly streamed board zones and live edits.
- **Improved Coverage, Ground-Floor Priority & Tuned Defaults**: Switched boundary feathering to preserve a wider full-strength indoor/ground core, prioritized ground-floor and camera-focus probes on reset, and tuned default Stability (`0.97`), Normal Bias (`0.55`), and View Bias (`0.05`) (auto-migrated) to remove self-shadowing artifacts while keeping crisp shadows under roofs and canopies.
- **Performance & UI Polish**: Faster GPU distance blending, cached command/shader bindings, zero-allocation light sorting and UI rendering, full Russian localization for status/toggle labels, improved chat input hotkey detection, and clean window/focus state handling.

### Русский
- **Устранены протечки света сквозь стены и засветка коридоров**: Исправлена протечка наружного света через тонкие стены и восстановлено корректное затенение интерьеров в узких коридорах среди сплошной породы.
- **Естественный золотистый свет факелов на дереве**: Исправлено чрезмерное покраснение мульти-отскока от факелов и каминов на тёмных деревянных полах — возвращён тёплый золотисто-янтарный оттенок при сохранении сочного зелёного отскока травы и цветного магического свечения.
- **Исправлена трассировка под прямыми углами солнца**: Устранены артефакты воксельного реймарчинга при кардинальных азимутах солнца и неточности шага по грубой сетке, улучшена фильтрация границ проб и подавление «светлячков» в линейном пространстве.
- **Мгновенная релокация проб и сохранение кэша при скролле**: Пробы внутри твёрдых блоков смещаются в свободное пространство до первой трассировки; цвета поверхностей и захваченное свечение переносятся при движении камеры, устаревшие метки света очищаются автоматически, а зеркальные блики отфильтровываются.
- **Мультиплеерный `TSDynamicLights` и авто-обновление доски**: Добавлена поддержка удалённых источников `TSDynamicLights` на клиентах игроков в мультиплеере, согласован профиль конуса прожекторов, убрано дублирование огней и добавлена автоматическая перевокселизация при подгрузке зон и редактировании карты.
- **Улучшенная зона охвата, приоритет нижних этажей и новые значения по умолчанию**: Анизотропный фейд границ сохраняет более широкую зону полной силы GI в помещениях, при сбросе сначала просчитываются нижние этажи и область у камеры, а обновлённые значения Стабильности (`0.97`), Смещения по нормали (`0.55`) и Смещения к камере (`0.05`) (с автомиграцией) убирают самозатенение и сохраняют чёткие тени под крышами и кронами.
- **Производительность и полировка интерфейса**: Ускорено смешивание дистанций на GPU, кэшированы привязки шейдеров и команд, убраны лишние аллокации при сортировке огней и отрисовке UI, переведены русские статусы и переключатели, улучшена проверка ввода текста для хоткея и сброс состояния при потере фокуса.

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
