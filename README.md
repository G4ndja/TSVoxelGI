# TSVoxelGI

> **Vibecoded**

| Before / До | After / После |
| :---: | :---: |
| ![Town house in the shade of a sunny square, without the mod](https://raw.githubusercontent.com/G4ndja/TSVoxelGI/main/docs/before_house.jpg) | ![Town house in the shade of a sunny square, with TSVoxelGI](https://raw.githubusercontent.com/G4ndja/TSVoxelGI/main/docs/after_house.jpg) |
| ![Tavern lit by candles, with the roof cut away, without the mod](https://raw.githubusercontent.com/G4ndja/TSVoxelGI/main/docs/before_tavern.jpg) | ![Tavern lit by candles, with the roof cut away, with TSVoxelGI](https://raw.githubusercontent.com/G4ndja/TSVoxelGI/main/docs/after_tavern.jpg) |
| ![Market stalls at night, without the mod](https://raw.githubusercontent.com/G4ndja/TSVoxelGI/main/docs/before_market.jpg) | ![Market stalls at night, with TSVoxelGI](https://raw.githubusercontent.com/G4ndja/TSVoxelGI/main/docs/after_market.jpg) |
| ![Porch with a lantern on a sunny morning, without the mod](https://raw.githubusercontent.com/G4ndja/TSVoxelGI/main/docs/before_street.jpg) | ![Porch with a lantern on a sunny morning, with TSVoxelGI](https://raw.githubusercontent.com/G4ndja/TSVoxelGI/main/docs/after_street.jpg) |

The house from the first row together with [TSCustomLut](https://thunderstore.io/c/talespire/p/TSModding/TSCustomLut/) / Дом из первой пары вместе с TSCustomLut:

![Town house with TSVoxelGI and TSCustomLut](https://raw.githubusercontent.com/G4ndja/TSVoxelGI/main/docs/with_customlut.jpg)

**I recommend using this mod with my other mods!**

**Рекомендую использовать с другими моими модами!**

- [TSDynamicWeatherEffects](https://thunderstore.io/c/talespire/p/TSModding/TSDynamicWeatherEffects/)
- [TSCustomLut](https://thunderstore.io/c/talespire/p/TSModding/TSCustomLut/)
- [TSTerrainGenerator](https://thunderstore.io/c/talespire/p/TSModding/TSTerrainGenerator/)
- [TSDynamicFoV](https://thunderstore.io/c/talespire/p/TSModding/TSDynamicFoV/)
- [TSDynamicLights](https://thunderstore.io/c/talespire/p/TSModding/TSDynamicLights/)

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
- Keep **Hold: Before** pressed to see the picture without the mod.
- A double click on a slider resets it. The mouse wheel moves it by one step, and with **Shift** it moves slowly.
- **Indoor Darkness** sets how dark rooms without lamps get. Lower it if you cannot see the board.

### Installation

Install the mod with **Gale** or **r2modman**. Only you need it.

### Good to know

- Needs DirectX 11 and a graphics card with some headroom. Tested only on an RTX 4070 SUPER so far. Please [report](https://github.com/G4ndja/TSVoxelGI/issues) problems on other cards.
- Light is calculated around the place you look at, up to 32 metres away.
- **Spacing** under **Quality** sets how fine the light is. 1 m is the finest and shows soft shadows under furniture. 2 m reaches 40 metres and suits graphics cards with little memory.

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
- Удерживайте **Держать: до**, чтобы увидеть картинку без мода.
- Двойной щелчок по ползунку возвращает исходное значение. Колесо мыши двигает его на один шаг, а с **Shift** он идёт медленно.
- **Темнота помещений** задаёт, насколько темно в комнатах без ламп. Уменьшите её, если доску плохо видно.

### Установка

Установите мод через **Gale** или **r2modman**. Он нужен только вам.

### Полезно знать

- Нужны DirectX 11 и видеокарта с запасом. Пока мод проверен только на RTX 4070 SUPER. О проблемах на других картах [пишите](https://github.com/G4ndja/TSVoxelGI/issues).
- Свет рассчитывается вокруг места, на которое вы смотрите, на расстоянии до 32 метров.
- **Шаг проб** в разделе **Качество** задаёт детальность света. 1 м самый точный и показывает мягкие тени под мебелью. 2 м достаёт до 40 метров и подходит видеокартам с малым объёмом памяти.

---

### Credits

- Login screen entry adapted from [SetInjectionFlag](https://github.com/TaleSpire-Modding/SetInjectionFlag) by Barry Coding and HolloFox (MIT).
- Light probes follow the DDGI papers by Zander Majercik and colleagues (JCGT 2019, 2021).

[Third-party notices](https://github.com/G4ndja/TSVoxelGI/blob/main/THIRD-PARTY-NOTICES.md) · [MIT License](https://github.com/G4ndja/TSVoxelGI/blob/main/LICENSE)
