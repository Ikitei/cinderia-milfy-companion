# ART_STATUS

## Чиби 0.8.0 — архивная сборка

- HERO_HEAD_RATIO=0.47, CHIBI_ANCHOR=0.795, HEAD_Y_SCALE=HEAD_XZ_SCALE=1.85, BODY_Y_SCALE=0.55, BODY_XZ_SCALE=0.70. Голова масштабируется равномерно относительно сустава Neck. Веса скелета сглаживают переход к телу. Хвостики укорочены, чёлка приподнята при рендере.
- Первый кадр idle, альфа ≥ 128, от макушки до линии шеи. Голова **41×39 пикселей**, высота силуэта 84 пикселя. Доля головы **39/84 = 46,4%**, ширина/высота **41/39 = 1,051**.
- Камера, точка привязки и линия пола общие. Проверены оба превью и все 22 PNG в формате RGBA. В ZIP 23 файла по manifest.json, включая DLL.

## История предыдущих сборок


## Результат 30.12.2026

Для атласа сохранён вариант A: исходные кадры Milfy берутся из `pack/Milfy.vrm` собственным CPU-рендерером `tools/render_vrm.py`, после чего к каждому кадру применяется непрерывный hero-style proportion transform.

- GLB разобран: 250 nodes, 26 meshes, 5 materials, 9 встроенных PNG, 26 skins.
- Извлечены и сохранены оригинальные текстуры модели в `pack/vrm_textures/`.
- Реализованы node transforms, inverse bind matrices, 4-weight skinning, ортографическая 3/4-камера, bilinear sampling, z-buffer, restrained cel-tone и контур для читаемости в 96x96.
- 8 кадров: 2 idle, 4 walk, cast, hurt; pivot оставлен у ступней.
- В idle/walk руки процедурно опущены из T-позы VRM; cast/hurt имеют отдельные позы.
- Добавлен непрерывный warp вокруг шеи: голова вместе с волосами и лицом увеличена, туловище и конечности укорочены, а точки соединения шеи/плеч/бёдер и линия ступней остаются общими.
- Целевая пропорция головы — **36% высоты спрайта**. Она измерена по `ref/hero_reference.png` как доля силуэта от верхней точки волос до линии ступней; это соответствует диапазону 1/3–2/5 из задания.
- `pack/milfy_sheet.png` сохранён в формате 768x96 RGBA (8 кадров по 96x96), `ref/milfy_vrm_preview.png` обновлён и просмотрен после генерации.

Повторная попытка извлечения героя из `E:\SteamLibrary\steamapps\common\Cinderia\Cinderia_Data\StreamingAssets\aa` подтвердила наличие большого набора Spine Addressables, но отдельный ассет главного героя не удалось надёжно декодировать доступными локальными инструментами. Поэтому измерение выполнено по `ref/hero_reference.png`; сам `ref/hero_reference.png` не изменялся.

Исходная модель VRM не распространяется.
# Арт 0.7.0

## Арт 0.8.0 — directional chibi render

- `tools/render_vrm.py` теперь использует `HERO_HEAD_RATIO=0.50`, `CHIBI_ANCHOR=0.75`, `BODY_Y_SCALE=0.80`, `HEAD_Y_SCALE=2.40`; фактически измерено по формуле warp: **0.500** (50% высоты модели от верхней точки головы до шеи).
- Сохранены единые `floor_y`, `center_x`, scale и 96x96 pivot; VRM, `ref/hero_reference.png` и `src/Plugin.cs` не изменялись.
- Сгенерированы front idle (4), cast/hurt (по 1), а также walk/run по 8 направлениям, по 8 кадров на strip. Азимуты: down 0, downleft -45, left -90, upleft -135, up 180, upright 135, right 90, downright 45 градусов относительно 165° front camera.
- `ref/milfy_directions_preview.png` — контакт-лист всех направлений для визуальной проверки; `ref/milfy_vrm_preview.png` и `pack/milfy_sheet.png` обновлены.

Отрендерены отдельные RGBA-полосы 96x96: `idle.png` — 4 кадра дыхания, `walk.png` — 8 фаз шага, `run.png` — 8 фаз бега, `cast.png` и `hurt.png` — по одному кадру. Все полосы используют общую камеру, pivot и линию стоп; `milfy_sheet.png` оставлен контактным preview/fallback. Walk и run визуально просмотрены после генерации.
