# TSVoxelGI

> **Vibecoded**

## English

TSVoxelGI adds indirect lighting to TaleSpire on your screen. It uses a 3D grid of probes to estimate how much light reaches a surface from the sky, the sun and nearby lights. Walls and roofs can block that light. The prototype requires DirectX 11, compute shaders and deferred shading.

### Controls

- Press **F8** or use the **Voxel GI** dock button. **Esc** closes the menu. You can rebind F8 in your mod manager’s config editor.
- Hold **Before** to see the original image. Right-click a slider to restore its default. **EN / RU** changes the language.
- **Ambient Replace** controls how much of the original ambient light the mod replaces. Until probes have usable data, the original lighting stays visible.
- **Screen Cache** samples surface color. In HDR it also measures light on the visible face of a surface. Warm light from a wall or a bright emissive material can reach nearby objects. Turn this setting off to compare against sky, sun and local lights alone. The grid needs time to refill after switching.
- **Re-Voxelize** rebuilds geometry and lighting. Use it to compare settings from a fresh start. Allow time for the probes to update.

### Tuning and diagnostics

Closer probe spacing improves spatial detail and increases memory use. For faster updates, reduce the radius or increase the number of probes per frame. The latter costs more GPU time. The footer estimates the frames per cycle for a stationary camera. At 1 m spacing, 32 m radius and 384 probes per frame, a full cycle takes about 235 frames.

| View | What to look for |
| --- | --- |
| Final | The game with indirect lighting applied. |
| GI Only | Indirect lighting before surface color and material occlusion. |
| Voxels | Occupied cells and cached diffuse color. |
| Confidence | White means full coverage. Black means the original ambient is preserved. |
| Bias | Green means the sampling offset fits. Red means an obstacle shortened it. |

For visual comparisons, keep the camera still. Compare **Final** with **Hold Before**, then inspect the same surface in **GI Only** and **Confidence**. A dark spot in GI Only with white confidence can be a real shadow. A black spot in both views indicates missing coverage.

### Installation

Import the mod ZIP as a local mod in **Gale** or **r2modman**. The package keeps its original ID `TSVoxelGIprototipe` so previous settings carry over. For a local build with the GPU checks, run `.\build.ps1 -RebuildShader -SkipGale` in PowerShell with Unity 2021.3, TaleSpire and the configured BepInEx profile installed.

## Русский

TSVoxelGI добавляет непрямое освещение в TaleSpire только на вашем экране. Мод расставляет в пространстве точки замера света, или пробы. По ним он оценивает, сколько света от неба, солнца и ближайших ламп попадает на поверхности с учётом стен и крыш. Прототипу нужны DirectX 11, вычислительные шейдеры и отложенный рендеринг.

### Управление

- **F8** или кнопка **Voxel GI** на боковой панели открывает меню. **Esc** закрывает его. Переназначить F8 можно в редакторе настроек менеджера модов.
- Удерживайте **«До»**, чтобы увидеть исходную картинку. ПКМ по ползунку сбрасывает его значение. **EN / RU** меняет язык.
- **Замена Ambient** задаёт долю фонового освещения, которую заменяет мод. Пока пробы не получили пригодных данных, сохраняется исходное освещение.
- **Кэш экрана** уточняет цвет поверхности. В HDR мод также измеряет свет с видимой стороны объекта. Так тёплый свет от стены или светящегося материала попадает на соседние предметы. Для сравнения со светом только от неба, солнца и ламп выключите эту настройку. После переключения дайте сетке обновиться.
- **Перевокселизировать** заново строит геометрию и пересчитывает свет. При сравнении настроек дождитесь обновления проб.

### Настройка и диагностика

Чем меньше шаг проб, тем подробнее освещение и тем больше требуется видеопамяти. Чтобы ускорить обновление, уменьшите радиус или увеличьте число проб на кадр. Второй способ увеличит нагрузку на видеокарту. Внизу окна показана примерная длительность цикла при неподвижной камере. При шаге 1 м, радиусе 32 м и бюджете 384 пробы на кадр полный обход занимает около 235 кадров.

| Режим | Что показывает |
| --- | --- |
| Итог | Картинку игры с непрямым освещением. |
| Только GI | Непрямой свет до применения цвета материала и его карты затенения. |
| Воксели | Занятые ячейки и сохранённый цвет поверхности. |
| Доверие к GI | Белый показывает полное покрытие пробами. На чёрных участках сохраняется исходный фоновый свет. |
| Смещение | Зелёный означает полное смещение точки замера. Красный показывает, где смещение ограничено препятствием. |

Для сравнения оставьте камеру неподвижной. Сравните «Итог» с исходной картинкой, удерживая «До». Затем проверьте то же место в режимах «Только GI» и «Доверие к GI». Тёмное пятно при белой маске доверия может быть настоящей тенью. Чёрное пятно в обоих режимах указывает на нехватку данных.

### Установка

Импортируйте ZIP как локальный мод в **Gale** или **r2modman**. Пакет сохранил прежнее имя `TSVoxelGIprototipe`, поэтому настройки переносятся при обновлении. Для локальной сборки с проверками на видеокарте выполните в PowerShell `.\build.ps1 -RebuildShader -SkipGale`. Понадобятся Unity 2021.3, TaleSpire и настроенный профиль BepInEx.

---

## Credits & License

- Built-in `"Installed Mods:"` registration and modding flag support adapted from [SetInjectionFlag](https://github.com/TaleSpire-Modding/SetInjectionFlag) (`Barry Coding`, `HolloFox`, MIT).
- Algorithms adapted from Dynamic Diffuse Global Illumination (*Majercik et al.*, JCGT 2019/2021), Octahedral Unit Vector Encoding (*Cigolle et al.*, JCGT 2014), 3D DDA (*Amanatides & Woo*, 1987), and 3-Axis GPU Voxelization (*Crassin & Green*, 2012).
- See [THIRD-PARTY-NOTICES.md](https://github.com/G4ndja/TSVoxelGI/blob/main/THIRD-PARTY-NOTICES.md).
- Licensed under the [MIT License](https://github.com/G4ndja/TSVoxelGI/blob/main/LICENSE).
