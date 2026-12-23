using Cinemachine;
using StarterAssets;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.UI;
using Entry = Legacy.Vehicles.VehicleSeat.Entry;

namespace Legacy.Vehicles
{
    // Local input and camera belong to the player, not to the vehicle or the bot.
    [DefaultExecutionOrder(-40)]
    public sealed class SkatPlayer : MonoBehaviour
    {
        static readonly ProfilerMarker InitializeMarker = new("Skat.Player.Initialize");
        static readonly ProfilerMarker UpdateMarker = new("Skat.Player.Update");
        static readonly ProfilerMarker CrewLabelMarker = new("Skat.Player.CrewLabel");
        static readonly ProfilerMarker OnFootMarker = new("Skat.Player.OnFoot");
        static readonly ProfilerMarker OrbitMarker = new("Skat.Player.Orbit");
        static readonly ProfilerMarker AimMarker = new("Skat.Player.Aim");
        static readonly ProfilerMarker FocusMarker = new("Skat.Player.Focus");

        StarterAssetsInputs inputs;
        CinemachineVirtualCamera follow;
        SkatCraft craft;
        VehicleSeat seat;
        float yaw, pitch, idle, noticeUntil, nextLabel, boardingAngle;
        float previousHeading;
        int lastCameraFrame = -1;
        bool aiming;
        float callUntil, nextCall;
        float emergencyAt;
        string notice;
        Text label;
        SkatConditionHud condition;
        readonly RaycastHit[] sights = new RaycastHit[32];
        static string T(string russian, string english) => Language.Rus ? russian : english;

        void OnEnable() => CinemachineCore.CameraUpdatedEvent.AddListener(AfterCamera);
        void OnDisable() => CinemachineCore.CameraUpdatedEvent.RemoveListener(AfterCamera);

        void Start()
        {
            using var sample = InitializeMarker.Auto();
            inputs = FindFirstObjectByType<StarterAssetsInputs>();
            var cameraRoot = new GameObject("Skat chase camera");
            cameraRoot.transform.SetParent(transform, false);
            cameraRoot.SetActive(false);
            follow = cameraRoot.AddComponent<CinemachineVirtualCamera>();
            follow.Priority = 15;
            follow.m_Lens.FieldOfView = 61;
            var hud = new GameObject("Skat HUD", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            hud.transform.SetParent(transform, false);
            var canvas = hud.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 5;
            var scaler = hud.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1440, 900);
            scaler.matchWidthOrHeight = .4f;
            var bar = new GameObject("Crew", typeof(RectTransform), typeof(Image));
            bar.transform.SetParent(hud.transform, false);
            var background = bar.GetComponent<Image>();
            background.color = new Color(.025f,.055f,.085f,.84f);
            background.raycastTarget = false;
            var r = background.rectTransform;
            r.anchorMin = r.anchorMax = new Vector2(.5f,.115f);
            r.sizeDelta = new Vector2(780,74);
            var text = new GameObject("Interaction", typeof(RectTransform), typeof(Text));
            text.transform.SetParent(r, false);
            label = text.GetComponent<Text>();
            label.raycastTarget = false;
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.fontSize = 24;
            label.alignment = TextAnchor.MiddleCenter;
            label.rectTransform.anchorMin = Vector2.zero;
            label.rectTransform.anchorMax = Vector2.one;
            label.rectTransform.sizeDelta = new Vector2(-16,0);
            condition = SkatConditionHud.Create(hud.transform, label.font);
            bar.SetActive(false);
        }

        void Message(string text)
        {
            notice = text;
            noticeUntil = Time.time + 1.35f;
            nextLabel = 0;
        }

        void Show(string text)
        {
            bool visible = !string.IsNullOrEmpty(text);
            var bar = label.transform.parent.gameObject;
            if (bar.activeSelf != visible) bar.SetActive(visible);
            if (visible && label.text != text) label.text = text;
        }

        void Update()
        {
            using var sample = UpdateMarker.Auto();
            var game = GameManager.Single;
            var actor = game && game.player ? game.player.Character : null;
            var actual = VehicleSeat.For(actor);
            condition.Display(actual && actual.Seated && !actor.IsAnig && !actor.IsStun && !SkatCraft.InputBlocked
                ? actual.Body : null);
            if (!actor || actor.IsAnig || actor.IsStun || game.GameComplete)
            {
                if (craft) craft.Steer(Vector2.zero);
                seat = null;
                craft = null;
                aiming = false;
                follow.gameObject.SetActive(false);
                Show(null);
                return;
            }
            if (SkatCraft.InputBlocked)
            {
                if (craft) craft.Steer(Vector2.zero);
                Show(null);
                nextLabel = 0;
                return;
            }

            if (actual != seat)
            {
                if (craft) craft.Steer(Vector2.zero);
                seat = actual;
                craft = actual ? actual.GetComponent<SkatCraft>() : null;
                previousHeading = craft ? craft.transform.eulerAngles.y : 0;
                yaw = previousHeading;
                idle = 0;
                boardingAngle = seat && seat.Boarding ? -68f * seat.EntrySide : 0;
                pitch = 15;
                nextLabel = noticeUntil = callUntil = emergencyAt = 0;
                follow.gameObject.SetActive(seat);
            }
            if (!seat)
            {
                OnFoot(actor);
                return;
            }

            if (Input.GetKeyDown(KeyCode.E) && !seat.Exiting)
            {
                if (!seat.IsDriver && craft.Pilot.Driving && craft.Motor.Speed > 1.5f)
                {
                    craft.Pilot.RequestStop();
                    Message(T("Водитель тормозит. Нажмите E после остановки", "Stopping. Press E again when stopped"));
                }
                else if (craft.Motor.Speed > 1.5f)
                    Message(T("Остановите машину для выхода", "Stop before exiting"));
                else if (!seat.TryExit())
                {
                    emergencyAt = Time.time + 1.2f;
                    Message(T("Выход перекрыт    ·    Удерживайте E, чтобы выпрыгнуть", "Exit blocked    ·    Hold E to jump out"));
                }
            }
            if (!Input.GetKey(KeyCode.E) || craft.Motor.Speed > 1.5f) emergencyAt = 0;
            if (emergencyAt > 0 && Time.time >= emergencyAt)
            {
                emergencyAt = 0;
                if (!seat.TryExit()) seat.Release();
                return;
            }
            if (seat.IsDriver)
            {
                craft.Steer(seat.Seated && inputs ? inputs.move : Vector2.zero);
                RequestCompanion();
            }
            bool controls = craft.TurretController == actor;
            if (controls != aiming)
            {
                aiming = controls;
                idle = nextLabel = 0;
            }
            Orbit();
            if (Time.time < nextLabel) return;
            using var labelSample = CrewLabelMarker.Auto();
            nextLabel = Time.time + .1f;
            if (Time.time < noticeUntil) { Show(notice); return; }
            if (!seat.Seated)
            {
                Show(seat.Exiting ? T("Выход…", "Exiting…") : T("Посадка    ·    E   Отменить", "Boarding    ·    E   Cancel"));
                return;
            }
            var b = craft.Body;
            string motion = !b.Powered ? T("Нет питания", "No power") : !b.CanDrive ? T("Без хода", "Grounded")
                : Mathf.RoundToInt(craft.Motor.Speed) + T(" бл/с", " b/s");
            string station = !b.CanOperate ? T("Турель отключена", "Station offline")
                : !aiming ? T("Турель у оператора", "Gunner in control")
                : !seat.IsDriver ? T("Оператор", "Gunner")
                : craft.Operator.Boarding ? T("Оператор садится", "Gunner boarding")
                : craft.Operator.Exiting ? T("Оператор выходит", "Gunner leaving")
                : craft.Companion.Approaching ? T("Союзник идёт", "Ally approaching")
                : callUntil > 0 ? T("Вызов союзника…", "Calling teammate…")
                : craft.Operator.AvailableToBot ? T("Турель у вас    ·    G   Позвать бота", "Your turret    ·    G   Call bot")
                : T("Турель у вас", "Your turret");
            string keys = seat.IsDriver ? T("WASD   Ход", "WASD   Drive") : T("Мышь   Обзор", "Mouse   Look");
            if (!seat.IsDriver && craft.Pilot.Driving)
                station = craft.Pilot.Order switch
                {
                    SkatOrder.Advance => T("Выдвижение", "Advancing"),
                    SkatOrder.Patrol => T("Патруль", "Patrolling"),
                    SkatOrder.Support => T("Поддержка союзников", "Supporting allies"),
                    SkatOrder.Defend => T("Защита базы", "Defending base"),
                    SkatOrder.Regroup => T("Возврат к стоянке", "Returning to depot"),
                    _ => T("Остановка", "Stopped")
                };
            if (aiming)
            {
                keys += T("    ·    ЛКМ   Огонь", "    ·    LMB   Fire");
                if (seat.IsDriver) keys += T("    ·    ПКМ   По курсу", "    ·    RMB   Face forward");
            }
            string exit = !seat.IsDriver && craft.Pilot.Driving && craft.Motor.Speed > 1.5f
                ? T("    ·    E   Остановить", "    ·    E   Stop") : T("    ·    E   Выйти", "    ·    E   Exit");
            Show(motion + "    ·    " + station + "\n" + keys + exit);
        }

        void RequestCompanion()
        {
            if (!seat.Seated || craft.Companion.Approaching || !craft.Body.CanOperate || !craft.Operator.AvailableToBot)
            {
                callUntil = 0;
                return;
            }
            if (Input.GetKeyDown(KeyCode.G))
            {
                if (craft.Motor.Speed > .5f) Message(T("Остановитесь для посадки союзника", "Stop to pick up a teammate"));
                else { callUntil = Time.time + 4; nextCall = 0; }
            }
            if (callUntil == 0 || Time.time < nextCall) return;
            // Bots may be airborne when the driver calls. Give nearby allies time to land.
            nextCall = Time.time + .25f;
            if (craft.Motor.Speed > .5f || craft.Companion.Call()) callUntil = 0;
            else if (Time.time >= callUntil)
            {
                callUntil = 0;
                Message(T("Нет союзника со свободным подходом", "No teammate with a clear path"));
            }
        }

        void OnFoot(Character actor)
        {
            bool driverKey = Input.GetKeyDown(KeyCode.E);
            bool operatorKey = Input.GetKeyDown(KeyCode.F);
            if (!driverKey && !operatorKey && Time.time < nextLabel) return;
            using var sample = OnFootMarker.Auto();
            Vector3 from = actor.transform.position;
            SkatCraft near = null;
            float best = 20f * 20f;
            bool available = false, canYield = false;
            Entry driver = Entry.Unavailable, station = Entry.Unavailable;
            for (int i = 0; i < SkatFleet.Count; i++)
            {
                var vehicle = SkatFleet.At(i);
                if (!vehicle || !vehicle.isActiveAndEnabled) continue;
                float sq = (vehicle.transform.position - from).sqrMagnitude;
                if (sq >= 20f * 20f || (available && sq >= best)) continue;
                if (sq > 36f && (vehicle.Stuck || vehicle.Occupied || vehicle.Motor.Speed > 1.5f ||
                    (!vehicle.Body.CanDrive && !vehicle.Body.CanOperate))) continue;
                // Two vehicles may have stopped side by side. Prefer an accessible
                // seat to a closer blocked hull. Use the same selection for input.
                var front = sq <= 36f ? vehicle.Driver.CheckEntry(actor) : Entry.Unavailable;
                var rear = sq <= 36f ? vehicle.Operator.CheckEntry(actor) : Entry.Unavailable;
                bool takeOver = sq <= 36f && vehicle.Pilot.CanYield(actor);
                bool canUse = takeOver || CanEnter(front) || CanEnter(rear);
                if ((available && !canUse) || (available == canUse && sq >= best)) continue;
                near = vehicle;
                best = sq;
                available = canUse;
                driver = front;
                station = rear;
                canYield = takeOver;
            }
            if (!near)
            {
                nextLabel = Time.time + .1f;
                var home = NearestDepot(actor.team, from);
                if (home)
                {
                    var guide = home.Pilot.DepotGuide(from);
                    var relative = GameManager.Single.MainCamera.transform.InverseTransformPoint(guide);
                    string side = relative.z < 0 ? T("позади", "behind") :
                        Mathf.Abs(relative.x) < 6 ? T("впереди", "ahead") :
                        relative.x < 0 ? T("слева", "left") : T("справа", "right");
                    string title = guide == home.Pilot.Home ? T("Стоянка «Ската» ", "Skat parking ") :
                        T("К «Скату» через тоннель ", "Skat tunnel entrance ");
                    Show(title + side + "    ·    " + Mathf.CeilToInt(Vector3.Distance(from, guide)) + T(" бл.", " b"));
                }
                else Show(null);
                return;
            }
            var choice = best > 36 ? null : driverKey ? near.Driver : operatorKey ? near.Operator : null;
            if (choice)
            {
                if (choice.IsDriver && canYield)
                {
                    near.Pilot.YieldSeat();
                    Message(T("Водитель уступает место", "Driver giving up the seat"));
                    return;
                }
                if (choice.TryEnter(actor, out var reason)) { Show(null); return; }
                // Do not leave stale advice over a valid grab during a short jump.
                if (reason == Entry.Unavailable) Message(EntryHint(reason, choice.IsDriver));
                else nextLabel = 0;
            }
            if (Time.time < nextLabel) return;
            nextLabel = Time.time + .1f;
            if (Time.time < noticeUntil) { Show(notice); return; }
            if (!near.Body.CanDrive && !near.Body.CanOperate)
            {
                Show(best < 36 ? T("СКАТ    ·    Остов", "SKAT    ·    Wreck") : null);
                return;
            }
            if (best <= 36f)
            {
                string stuck = near.Stuck ? T("Застрял    ·    ", "Stuck    ·    ") : "";
                // Show both keys before takeoff. The grab window can be shorter than a jump.
                if (canYield)
                    Show(T("E    Попросить водителя уступить место", "E    Ask the driver to step out") +
                        "\n" + SeatHint(station, false));
                else if (driver == Entry.TooLow && station == Entry.TooLow)
                    Show((near.Stuck ? stuck + T("Подпрыгните у борта", "Jump beside the hull") : EntryHint(driver, true)) +
                        T("\nВ прыжке    E   Водитель    ·    F   Оператор",
                        "\nWhile jumping    E   Driver    ·    F   Gunner"));
                else if (driver == station && driver != Entry.Walk && driver != Entry.Climb && driver != Entry.Damaged)
                    Show((near.Stuck ? stuck : T("СКАТ    ·    ", "SKAT    ·    ")) + EntryHint(driver, true));
                else
                    Show(stuck + SeatHint(driver, true) + "\n" + SeatHint(station, false));
                return;
            }
            if (near.Occupied || near.Motor.Speed > 1.5f) { Show(null); return; }
            var local = GameManager.Single.MainCamera.transform.InverseTransformPoint(near.transform.position);
            string arrow = local.x < 0 ? " < " : " > ";
            Show(T("СКАТ", "SKAT") + arrow + Mathf.CeilToInt(Mathf.Sqrt(best)) +
                T(" бл.    Подойдите к борту", " b    Approach from the side"));
        }

        static bool CanEnter(Entry entry) => entry == Entry.Walk || entry == Entry.Climb;

        static SkatCraft NearestDepot(Character.Team team, Vector3 from)
        {
            SkatCraft nearest = null;
            float best = float.PositiveInfinity;
            for (int i = 0; i < SkatFleet.Count; i++)
            {
                var vehicle = SkatFleet.At(i);
                if (!vehicle || !vehicle.isActiveAndEnabled || vehicle.Team != team || !vehicle.Pilot.Remote ||
                    vehicle.Stuck || vehicle.Occupied || !vehicle.Body.CanDrive || !vehicle.Driver.Available ||
                    vehicle.Motor.Speed > 1.5f) continue;
                var pilot = vehicle.Pilot;
                if ((vehicle.transform.position - pilot.Home).sqrMagnitude > 12 * 12) continue;
                float zone = Mathf.Max(74f, Vector3.Distance(pilot.Home, pilot.InfantrySpawn) + 6f);
                if ((from - pilot.InfantrySpawn).sqrMagnitude > zone * zone) continue;
                float sq = (vehicle.transform.position - from).sqrMagnitude;
                if (sq >= best) continue;
                best = sq;
                nearest = vehicle;
            }
            return nearest;
        }

        static string SeatHint(Entry entry, bool driver)
        {
            var name = driver ? T("Водитель", "Driver") : T("Оператор", "Gunner");
            if (entry == Entry.Walk || entry == Entry.Climb)
                return (driver ? "E    " : "F    ") + name + "    ·    " +
                    (entry == Entry.Climb ? T("Подтянуться", "Climb aboard") : T("Сесть", "Board"));
            return name + "    ·    " + EntryHint(entry, driver);
        }

        static string EntryHint(Entry entry, bool driver) => entry switch
        {
            Entry.TooLow => T("Вы ниже борта. Подпрыгните или выйдите на край",
                "Too low. Jump by the side or climb to the rim"),
            Entry.TooHigh => T("Опуститесь до уровня кресла", "Drop to seat height"),
            Entry.JumpCloser => T("Подпрыгните к борту и нажмите E или F", "Jump toward the side and press E or F"),
            Entry.OtherSide => T("Нет опоры. Подойдите с другого борта", "No handhold. Try the opposite side"),
            Entry.NoHold => T("Поручни и подножки разрушены", "Steps and handholds destroyed"),
            Entry.Obstructed => T("Проход перекрыт. Сместитесь вдоль борта", "Path blocked. Move along the side"),
            Entry.Occupied => T("Место занято", "Seat occupied"),
            Entry.Moving => T("Дождитесь остановки", "Wait for the vehicle to stop"),
            Entry.Damaged => driver ? T("Машина не на ходу", "Vehicle immobilized") : T("Пост отключён", "Station offline"),
            Entry.Hostile => T("Внутри противник", "Enemy aboard"),
            Entry.Busy => T("Завершите текущее действие", "Finish your current action"),
            Entry.TooFar => T("Подойдите ближе к борту", "Move closer to the side"),
            _ => T("Посадка недоступна", "Cannot board")
        };

        void Orbit()
        {
            using var sample = OrbitMarker.Auto();
            var tr = craft.transform;
            float heading = tr.eulerAngles.y;
            // Independent world yaw while operating the turret. Follow steering
            // only in chase view, keeping the old view across ownership changes.
            if (!aiming) yaw += Mathf.DeltaAngle(previousHeading, heading);
            previousHeading = heading;
            var look = inputs ? inputs.look : Vector2.zero;
            if (aiming && seat.IsDriver && Input.GetMouseButton(1))
            {
                yaw = Mathf.MoveTowardsAngle(yaw, heading, 360f * Time.deltaTime);
                pitch = Mathf.MoveTowards(pitch, 15f, 100f * Time.deltaTime);
            }
            else if (look.sqrMagnitude > .001f)
            {
                idle = 0;
                yaw += look.x;
                pitch = Mathf.Clamp(pitch + look.y, -12, 58);
            }
            else if (!aiming && (idle += Time.deltaTime) > .9f && seat.IsDriver && craft.Motor.Speed > 1)
                yaw = Mathf.LerpAngle(yaw, heading, 4 * Time.deltaTime);

            // Show the handrail and both legs from the boarding side, then settle behind the pilot.
            float sideView = !seat.Seated ? -68f * seat.EntrySide : 0;
            boardingAngle = Mathf.Lerp(boardingAngle, sideView, 1 - Mathf.Exp(-6f * Time.deltaTime));
            Quaternion rotation = Quaternion.Euler(pitch, yaw + boardingAngle, 0);
            Vector3 pivot = tr.position + Vector3.up * 1.85f;
            Vector3 away = rotation * Vector3.back;
            float distance = seat.IsDriver ? 8.5f : 6.5f;
            if (Physics.SphereCast(pivot, .24f, away, out var hit, distance, 1 << 9, QueryTriggerInteraction.Ignore))
                distance = Mathf.Max(.3f, hit.distance - .16f);
            follow.transform.SetPositionAndRotation(pivot + away * distance, rotation);
        }

        void AfterCamera(CinemachineBrain brain)
        {
            // Align with the displayed reticle after Cinemachine has applied the current look input.
            if (!aiming || !seat || !seat.Seated || !craft || !inputs ||
                lastCameraFrame == Time.frameCount || SkatCraft.InputBlocked) return;
            var game = GameManager.Single;
            if (!game.player || brain.OutputCamera != game.MainCamera) return;
            var actor = game.player.Character;
            if (!actor || seat.Occupant != actor || craft.TurretController != actor) return;
            using var sample = AimMarker.Auto();
            lastCameraFrame = Time.frameCount;
            craft.Operate(actor, Focus(game.MainCamera), inputs.shoting);
        }

        Vector3 Focus(Camera camera)
        {
            using var sample = FocusMarker.Auto();
            Ray ray = camera.ScreenPointToRay(new Vector2(Screen.width * .5f, Screen.height / 1.58f));
            float distance = 180f;
            int count = Physics.RaycastNonAlloc(ray, sights, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var t = sights[i].collider.transform;
                if (craft.IsCrewCollider(t)) continue;
                distance = Mathf.Min(distance, sights[i].distance);
            }
            var p = ray.GetPoint(distance);
            return SkatFleet.Trace(ray.origin, p, craft, out var impact) ? impact.point : p;
        }
    }
}
