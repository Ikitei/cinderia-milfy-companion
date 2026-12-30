# Cinderia Milfy Companion 0.1.1

[Русский](#русский) · [English](#english)

## Русский

Милфи — чиби-компаньон с 2D-спрайтами. В забеге она следует за героем, атакует врагов и уклоняется от ударов. Вне боя она собирает добычу и приносит её герою. Если рюкзак заполнен, Милфи сохраняет предметы и повторяет попытку позже.

Это фанатский мод. Проект не связан с авторами Cinderia.

![Милфи в восьми направлениях](ref/milfy_directions_preview.png)

### Что нового в 0.1.1

- Все анимации Милфи заново отрендерены в **384 × 384 пикселя на кадр** вместо 96 × 96. Теперь на кадр приходится в 16 раз больше пикселей, поэтому лучше видны лицо, волосы и детали одежды.
- Обновлённая DLL рассчитывает плотность пикселей по высоте кадра. Размер Милфи в игровом мире остаётся прежним.
- Для кадров крупнее 96 × 96 включена билинейная фильтрация. Старые спрайты 96 × 96 по-прежнему поддерживаются с точечной фильтрацией.

**Обновление с 0.1.0.** Закройте игру и замените `CinderiaMilfyCompanion.zip` в `Mods`. При ручной установке также замените `CinderiaMilfyCompanion.dll` в `BepInEx\plugins` файлом из нового архива. Если DLL устанавливает ZIP-загрузчик, не добавляйте вторую копию.

### Особенности

- Милфи ходит и бегает в восьми направлениях. Когда она останавливается, то продолжает смотреть в сторону движения.
- Над Милфи видна полоска здоровья. Через 4 секунды после падения она встаёт с полным запасом здоровья (60 HP) и получает секунду неуязвимости.
- Урон Милфи зависит от атаки героя. Если игра не передаёт её значение, Милфи наносит 12 единиц урона за удар.

### Управление

| Клавиша | Действие |
| --- | --- |
| F7 | Открыть или закрыть инвентарь Милфи. В нём видны HP, названия и количество предметов. |
| F8 | Попросить Милфи передать герою доступный предмет вне боя. |
| F9 | Телепортировать Милфи к герою и выровнять её по его модели. |

### Установка

Понадобятся **[Cinderia](https://store.steampowered.com/app/3214610/Cinderia/)** и **[BepInEx](https://github.com/BepInEx/BepInEx)**. Скачайте [CinderiaMilfyCompanion.zip](https://github.com/Ikitei/cinderia-milfy-companion/releases/download/v0.1.1/CinderiaMilfyCompanion.zip) и положите архив целиком в папку `Mods` в каталоге игры. Из него мод читает спрайты.

- **Вручную.** Извлеките из архива только `CinderiaMilfyCompanion.dll` в `BepInEx\plugins`. Оставьте ZIP в `Mods`.
- **Через ZIP-загрузчик.** Если загрузчик устанавливает DLL из архива в `Mods`, вторая копия DLL не нужна.

### Превью действий

![Анимации действий Милфи](ref/actions.png)

### Для разработчиков

В [pack/manifest.json](pack/manifest.json) перечислены все 37 файлов архива. Подробности о механиках есть в [STATUS.md](STATUS.md), о подготовке графики — в [ART_STATUS.md](ART_STATUS.md). Исходная модель Milfy.vrm не распространяется и для игры не требуется.

Код мода распространяется по [лицензии MIT](LICENSE).

---

## English

Milfy is a chibi companion with 2D sprites. During a run, she follows your hero, attacks enemies and dodges hits. Outside combat, she picks up loot and brings it to you. If your backpack is full, she holds on to the items and tries again later.

This is a fan-made mod with no affiliation with the developers of Cinderia.

![Milfy facing eight directions](ref/milfy_directions_preview.png)

### What’s new in 0.1.1

- All of Milfy’s animations have been re-rendered at **384 × 384 pixels per frame**, up from 96 × 96. Each frame now has 16 times as many pixels, making facial features, hair and clothing easier to see.
- The updated DLL adjusts pixels per unit based on frame height, keeping Milfy the same size in the game world.
- Frames larger than 96 × 96 use bilinear filtering. Legacy 96 × 96 sprites still use point filtering.

**Upgrading from 0.1.0.** Close the game and replace `CinderiaMilfyCompanion.zip` in `Mods`. For manual installations, also replace `CinderiaMilfyCompanion.dll` in `BepInEx\plugins` with the file from the new ZIP. If your ZIP loader installs the DLL, skip the manual copy.

### Features

- She walks and runs in eight directions and keeps facing the same way when she stops.
- A health bar above Milfy shows her HP. When knocked down, she gets back up after four seconds with full health (60 HP) and one second of invulnerability.
- Milfy's damage scales with the hero's attack. If that stat is unavailable, she deals 12 damage per hit.

### Controls

| Key | Action |
| --- | --- |
| F7 | Open or close Milfy’s inventory to see her HP, item names and quantities. |
| F8 | Ask Milfy to hand over an available item outside combat. |
| F9 | Teleport Milfy to your hero and realign her sprite with the hero’s model. |

### Installation

You need **[Cinderia](https://store.steampowered.com/app/3214610/Cinderia/)** and **[BepInEx](https://github.com/BepInEx/BepInEx)**. Download [CinderiaMilfyCompanion.zip](https://github.com/Ikitei/cinderia-milfy-companion/releases/download/v0.1.1/CinderiaMilfyCompanion.zip) and place the intact archive in the `Mods` folder inside the game directory. Milfy loads her sprites from this ZIP.

- **Manual installation.** Extract only `CinderiaMilfyCompanion.dll` to `BepInEx\plugins`. Keep the ZIP in `Mods`.
- **ZIP loader.** If your loader installs the DLL from the ZIP in `Mods`, skip the manual extraction.

### Action preview

![Milfy’s action animations](ref/actions.png)

### For developers

[pack/manifest.json](pack/manifest.json) lists all 37 files in the archive. See [STATUS.md](STATUS.md) for gameplay details and [ART_STATUS.md](ART_STATUS.md) for the art workflow. Both documents are in Russian. The original Milfy.vrm model is excluded from the package and is not required to play.

The mod code is available under the [MIT License](LICENSE).
