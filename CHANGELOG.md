# Changelog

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
