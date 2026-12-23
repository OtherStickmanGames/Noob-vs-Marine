# «Скат» в Unity Profiler

Для проверки в браузере включите **Development Build** и **Autoconnect Profiler** в [настройках Web для Unity 6](https://docs.unity3d.com/6000.0/Documentation/Manual/web-build-settings.html). Для первого замера оставьте **Deep Profiling** выключенным. В окне Profiler выберите подключённый Web Player, откройте **CPU Usage → Hierarchy** и введите `Skat.` в поле поиска.

Сначала найдите дорогой кадр и сравните его с соседним в **Timeline**. В **Hierarchy** смотрите **Total** для всей операции, **Self** для её собственного времени и **Calls** для числа вызовов. Время родителя уже включает вложенные маркеры.

| Что проверять | Маркеры |
|---|---|
| Водители и манёвры | `Skat.Driver.Update` → `Drive`, `Crossing`, `Passing`, `Recovery`. У датчиков ищите `TrafficAhead` и `TurnClearance`. |
| Выбор задания и поиск экипажа | `Skat.Orders.`, `Skat.Driver.Dispatch`, `Skat.Recruit.`, `Skat.Companion.`, `Skat.Walk.` |
| Бюджет 0,65 мс для всех запросов за кадр | **Total** у `Skat.RouteBatch`. Внутри видны `Skat.Route.RunSingle` либо `Skat.Route.Schedule`, а также `Skat.Route.Complete`. Не прибавляйте длительность задач на рабочих потоках к ожиданию на главном. |
| Проходимость и перепроверка грунта | `Skat.Route.LaneClear`, `PassageClear`, `ShoulderProbe`, `Revalidate`, `EscapeStrip`, `DropOff`. Эти проверки могут выполняться вне пачки поиска. |
| Экипаж | `Skat.Seat.LateUpdate` → `Skat.Seat.Pose` → `Torso`, `ArmIK`, `LegIK`. Отдельно видны посадка и выход. |
| Физика | `Skat.Motor.FixedUpdate` → `GroundSupport`, `PreviewSupport`. Перестройка коллайдеров попадает в `Skat.Motor.RefreshShape`. Встроенный `Physics.Simulate` относится ко всей сцене. |
| Появление машин, возврат и проверка выхода | `Skat.Fleet.`, `Skat.Craft.Initialize`, `Skat.Model.`. Реакцию пешеходов ищите по `Skat.Traffic.` в обновлении пехоты. |
| Стрельба, обломки и повреждения | `Skat.Turret.`, `Skat.Fleet.Trace`, `Skat.Fleet.AreaDamage`, `Skat.FragmentProbe`, `Skat.Driver.ClearShot`, `Skat.Damage.`, `Skat.Fragments.` |
| Обновление графики, камеры и звука на CPU | `Skat.Mesh.`, `Skat.Hud.`, `Skat.Player.`, `Skat.Audio.` |

Маркеры охватывают участки кода транспорта. Для общей стоимости кадра учитывайте, что управление водителем, поза экипажа, физические шаги, поиск и обработка попаданий выполняются в разных частях цикла Unity. В одном кадре может быть несколько физических шагов или ни одного. Поиск по префиксу не выделяет из общих систем сцены время GPU, отрисовки или симуляции PhysX только для машин.
