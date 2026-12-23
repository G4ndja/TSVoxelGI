# TSVoxelGI

> **Vibecoded**

## English

Light in TaleSpire stops at the first surface it hits. With TSVoxelGI it bounces on: a campfire warms the whole cave wall, a room glows through its open door, and corners under a roof get dark.

### Features

- **Bounced light.** Torches, the sun and the sky light surfaces they do not reach directly. A red carpet tints the wall next to it.
- **Darker interiors.** The game lights every place evenly from the sky. The mod keeps that light out of closed rooms and caves.
- **Works with your lights.** Lamps in tiles and props count, and so do lights from TSDynamicLights.
- **Follows the board.** Build, open a door or switch off a lamp, and the light adapts within a second or two.
- **Only on your screen.** Nobody else needs the mod, and nothing is sent to them.

### Controls

- **F8** or the **Voxel GI** button on the right side opens the menu. **Esc** closes it. Change the key in the config editor of your mod manager.
- Hold **Hold: Before** to see the picture without the mod. Right-click a slider to reset it.
- **Indoor Darkness** sets how dark rooms without lamps get. Lower it if you cannot see the board.
- **Check for flicker** watches the board for 10 seconds and saves a report with pictures. Do not move the camera.

### Installation

Import the ZIP as a local mod in **Gale** or **r2modman**. Only you need it.

### Good to know

- Needs DirectX 11 and a graphics card with some headroom.
- **Spacing** in the **Adv** section sets how fine the light is. 1.0 is the finest and shows soft shadows under furniture. 2.0 reaches 40 metres instead of 32 and suits graphics cards with little memory.
- Light is calculated around the place you look at, up to 32 or 40 metres away.
- Up to version 0.5.1 the mod was called TSVoxelGIprototipe. Remove that copy: both together would light the board twice, so the new one does not start next to it.

---

## Русский

В TaleSpire свет заканчивается на первой поверхности. С TSVoxelGI он отражается дальше: костёр согревает всю стену пещеры, комната светится через открытую дверь, а в углах под крышей темнеет.

### Возможности

- **Отражённый свет.** Факелы, солнце и небо освещают и то, до чего не достают напрямую. Красный ковёр подкрашивает стену рядом.
- **Тёмные помещения.** Игра одинаково подсвечивает небом любое место. Мод не пускает этот свет в закрытые комнаты и пещеры.
- **Видит ваши светильники.** Учитываются лампы в тайлах и предметах, а также свет из TSDynamicLights.
- **Следит за доской.** Постройте стену, откройте дверь или погасите лампу, и свет подстроится за секунду-две.
- **Только на вашем экране.** Другим игрокам мод не нужен, и им ничего не передаётся.

### Управление

- **F8** или кнопка **Воксельный GI** справа открывает меню. **Esc** закрывает его. Сменить клавишу можно в редакторе настроек менеджера модов.
- Удерживайте **Удерж.: До**, чтобы увидеть картинку без мода. ПКМ по ползунку возвращает исходное значение.
- **Темнота помещений** задаёт, насколько темно в комнатах без ламп. Уменьшите её, если доску плохо видно.
- **Проверить мерцание** 10 секунд следит за доской и сохраняет отчёт с картинками. Камеру в это время не двигайте.

### Установка

Импортируйте ZIP как локальный мод в **Gale** или **r2modman**. Мод нужен только вам.

### Полезно знать

- Нужны DirectX 11 и видеокарта с запасом.
- **Шаг проб** в разделе **Доп** задаёт детальность света. 1.0 самый точный и показывает мягкие тени под мебелью. 2.0 достаёт до 40 метров вместо 32 и подходит видеокартам с малым объёмом памяти.
- Свет рассчитывается вокруг места, на которое вы смотрите, на расстоянии до 32 или 40 метров.
- До версии 0.5.1 мод назывался TSVoxelGIprototipe. Удалите ту копию: вместе они осветили бы доску дважды, поэтому рядом с ней новая версия не запускается.

---

### Credits

- Login screen entry adapted from [SetInjectionFlag](https://github.com/TaleSpire-Modding/SetInjectionFlag) by Barry Coding and HolloFox (MIT).
- Light probes follow the DDGI papers by Zander Majercik and colleagues (JCGT 2019, 2021).

[Third-party notices](https://github.com/G4ndja/TSVoxelGI/blob/main/THIRD-PARTY-NOTICES.md) · [MIT License](https://github.com/G4ndja/TSVoxelGI/blob/main/LICENSE)
