using Cinemachine;
using StarterAssets;
using TMPro;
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
        const float CloseRangeSq = 36f;
        const float ApproachRangeSq = 12f * 12f;

        readonly SkatWalk approachWalk = new SkatWalk();
        SkatCraft approachCraft;
        VehicleSeat approachSeat;
        ThirdPersonController approachController;
        NavBody approachBody;
        Vector3 approachDoor, approachCorner;
        bool approachDetour, approachUseWalk;
        float approachStartedAt, approachLastProgress, approachBestDist, approachDeadline;
        Vector2 approachInitialMove;
        bool approachMoveReleased, approachWasJump;

        string notice;
        TextMeshProUGUI label;
        SkatConditionHud condition;
        readonly RaycastHit[] sights = new RaycastHit[32];
        static string T(string russian, string english) => Language.Rus ? russian : english;

        void OnEnable() => CinemachineCore.CameraUpdatedEvent.AddListener(AfterCamera);
        void OnDisable()
        {
            CinemachineCore.CameraUpdatedEvent.RemoveListener(AfterCamera);
            CancelApproach();
        }
        void OnDestroy() => CancelApproach();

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
            ScreenshotModeController.SyncDynamicCanvases();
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
            var font = Resources.Load<TMP_FontAsset>("Fonts & Materials/Roboto-Bold SDF");
            if (!font) throw new MissingReferenceException("Missing TMP font: Fonts & Materials/Roboto-Bold SDF");
            var text = new GameObject("Interaction", typeof(RectTransform), typeof(TextMeshProUGUI));
            text.transform.SetParent(r, false);
            label = text.GetComponent<TextMeshProUGUI>();
            label.raycastTarget = false;
            label.richText = false;
            label.font = font;
            label.fontSize = 24;
            label.fontStyle = FontStyles.Normal;
            label.color = Color.white;
            label.alignment = TextAlignmentOptions.Center;
            label.textWrappingMode = TextWrappingModes.Normal;
            label.rectTransform.anchorMin = Vector2.zero;
            label.rectTransform.anchorMax = Vector2.one;
            label.rectTransform.sizeDelta = new Vector2(-16,0);
            condition = SkatConditionHud.Create(hud.transform, font);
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
                CancelApproach();
                if (craft) craft.Steer(Vector2.zero);
                seat = null;
                craft = null;
                aiming = false;
                follow.gameObject.SetActive(false);
                Show(null);
                return;
            }
            if (SkatCraft.InputBlocked || GameManager.IsPlayerInputBlocked)
            {
                CancelApproach();
                if (craft) craft.Steer(Vector2.zero);
                Show(null);
                nextLabel = 0;
                return;
            }

            if (actual != seat)
            {
                if (actual) CancelApproach();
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
            if (approachCraft)
            {
                if (driverKey || operatorKey)
                {
                    var requested = driverKey ? approachCraft.Driver : approachCraft.Operator;
                    if (requested == approachSeat)
                    {
                        if (Time.time - approachStartedAt > .25f)
                        {
                            CancelApproach();
                            Show(null);
                            return;
                        }
                    }
                    else if (requested && TryBeginSeatAction(actor, approachCraft, requested,
                        requested.IsDriver && approachCraft.Pilot.CanYield(actor)))
                    {
                        if (!approachCraft) return;
                    }
                }
                if (approachCraft)
                {
                    TickApproach(actor);
                    return;
                }
            }

            if (!driverKey && !operatorKey && Time.time < nextLabel) return;
            using var sample = OnFootMarker.Auto();
            Vector3 from = actor.transform.position;
            SkatCraft near = FindVehicle(actor, CloseRangeSq, false, out float best, out Entry driver, out Entry station, out bool canYield);

            if (driverKey || operatorKey)
            {
                var target = near;
                if (!target)
                    target = FindVehicle(actor, ApproachRangeSq, true, out _, out _, out _, out canYield);
                if (target)
                {
                    var choice = driverKey ? target.Driver : target.Operator;
                    if (TryBeginSeatAction(actor, target, choice, choice.IsDriver && canYield)) return;
                }
            }

            if (!near)
            {
                nextLabel = Time.time + .1f;
                Show(Time.time < noticeUntil ? notice : null);
                return;
            }
            if (Time.time < nextLabel) return;
            nextLabel = Time.time + .1f;
            if (Time.time < noticeUntil) { Show(notice); return; }
            if (!near.Body.CanDrive && !near.Body.CanOperate)
            {
                Show(T("СКАТ    ·    Остов", "SKAT    ·    Wreck"));
                return;
            }
            string stuck = near.Stuck ? T("Застрял    ·    ", "Stuck    ·    ") : "";
            // Show both keys before takeoff. The grab window can be shorter than a jump.
            if (canYield)
                Show(T("E    Попросить водителя уступить место", "E    Ask the driver to step out") +
                    "\n" + SeatHint(near, actor, near.Operator, station, false));
            else if (driver == Entry.TooLow && station == Entry.TooLow)
                Show((near.Stuck ? stuck + T("Подпрыгните у борта", "Jump beside the hull") : EntryHint(driver, true)) +
                    T("\nВ прыжке    E   Водитель    ·    F   Оператор",
                    "\nWhile jumping    E   Driver    ·    F   Gunner"));
            else if (driver == station && driver != Entry.Walk && driver != Entry.Climb && driver != Entry.Damaged &&
                !CanShowApproachHint(near, actor, near.Driver, driver))
                Show((near.Stuck ? stuck : T("СКАТ    ·    ", "SKAT    ·    ")) + EntryHint(driver, true));
            else
                Show(stuck + SeatHint(near, actor, near.Driver, driver, true) + "\n" +
                    SeatHint(near, actor, near.Operator, station, false));
        }

        SkatCraft FindVehicle(Character actor, float maxRangeSq, bool requireLook,
            out float best, out Entry driver, out Entry station, out bool canYield)
        {
            Vector3 from = actor.transform.position;
            var cam = GameManager.Single ? GameManager.Single.MainCamera : null;
            Vector3 camPos = cam ? cam.transform.position : from;
            Vector3 camForward = cam ? cam.transform.forward : actor.transform.forward;

            SkatCraft near = null;
            best = float.PositiveInfinity;
            bool available = false;
            canYield = false;
            driver = Entry.Unavailable;
            station = Entry.Unavailable;

            for (int i = 0; i < SkatFleet.Count; i++)
            {
                var vehicle = SkatFleet.At(i);
                if (!vehicle || !vehicle.isActiveAndEnabled) continue;
                float sq = (vehicle.transform.position - from).sqrMagnitude;
                if (sq > maxRangeSq || (available && sq >= best)) continue;
                if (requireLook)
                {
                    if (vehicle.Stuck || vehicle.Occupied || vehicle.Motor.Speed > 1.5f ||
                        (!vehicle.Body.CanDrive && !vehicle.Body.CanOperate)) continue;
                    Vector3 toVehicle = vehicle.transform.position - camPos;
                    if (toVehicle.sqrMagnitude > .01f && Vector3.Dot(camForward, toVehicle.normalized) < .35f)
                        continue;
                }
                // Two vehicles may have stopped side by side. Prefer an accessible
                // seat to a closer blocked hull. Use the same selection for input.
                var front = vehicle.Driver.CheckEntry(actor);
                var rear = vehicle.Operator.CheckEntry(actor);
                bool takeOver = vehicle.Pilot.CanYield(actor);
                bool canUse = takeOver || CanEnter(front) || CanEnter(rear) ||
                    (requireLook && (vehicle.CanBoard(actor, vehicle.Driver) || vehicle.CanBoard(actor, vehicle.Operator)));
                if ((available && !canUse) || (available == canUse && sq >= best)) continue;
                near = vehicle;
                best = sq;
                available = canUse;
                driver = front;
                station = rear;
                canYield = takeOver;
            }
            return near;
        }

        bool TryBeginSeatAction(Character actor, SkatCraft targetCraft, VehicleSeat targetSeat, bool yieldSeat)
        {
            if (!targetCraft || !targetSeat) return false;
            if (yieldSeat)
            {
                targetCraft.Pilot.YieldSeat();
                StartApproach(actor, targetCraft, targetSeat);
                Message(T("Водитель уступает место", "Driver giving up the seat"));
                return true;
            }
            if (targetSeat.TryEnter(actor, out var reason))
            {
                CancelApproach();
                Show(null);
                return true;
            }
            if (CanStartApproach(actor, targetCraft, targetSeat, reason) && StartApproach(actor, targetCraft, targetSeat))
                return true;
            if (reason == Entry.Unavailable) Message(EntryHint(reason, targetSeat.IsDriver));
            else nextLabel = 0;
            return false;
        }

        static bool CanStartApproach(Character actor, SkatCraft targetCraft, VehicleSeat targetSeat, Entry reason)
        {
            if (!actor || !targetCraft || !targetSeat || !targetSeat.HasApproachHold || targetCraft.Motor.Speed > 1.5f)
                return false;
            if (targetSeat.IsDriver ? !targetCraft.Body.CanDrive : !targetCraft.Body.CanOperate)
                return false;
            if (reason == Entry.Occupied)
                return targetSeat.IsDriver && (targetSeat.Exiting || targetCraft.Pilot.Leaving);
            if (!targetCraft.CanBoard(actor, targetSeat))
                return false;
            if (CanApproachReason(reason))
                return true;
            if (reason == Entry.TooLow || reason == Entry.TooHigh)
            {
                if (!targetSeat.TryGetApproachDoors(actor, actor.transform.position, out var primary, out var secondary))
                    return false;
                Vector3 delta = primary - actor.transform.position;
                delta.y = 0f;
                return delta.sqrMagnitude > 2.4f * 2.4f || (secondary - primary).sqrMagnitude > 1f;
            }
            return false;
        }

        bool StartApproach(Character actor, SkatCraft targetCraft, VehicleSeat targetSeat)
        {
            if (!actor.TryGetComponent(out ThirdPersonController ctrl) || !ctrl.enabled) return false;
            var body = PlayerBody(actor, ctrl);
            if (!targetSeat.TryGetApproachDoors(actor, actor.transform.position, out var primary, out var secondary))
                return false;

            bool useWalk = false;
            bool detour = false;
            Vector3 door = primary;
            Vector3 corner = default;
            if (!TryDirectOrCorner(actor, body, targetCraft.transform, primary, out detour, out corner))
            {
                if ((secondary - primary).sqrMagnitude > .25f &&
                    TryDirectOrCorner(actor, body, targetCraft.transform, secondary, out detour, out corner))
                {
                    door = secondary;
                }
                else
                {
                    if (!Pathfinder.Single || !Pathfinder.Single.Ready) return false;
                    useWalk = true;
                }
            }

            CancelApproach();
            approachCraft = targetCraft;
            approachSeat = targetSeat;
            approachController = ctrl;
            approachBody = body;
            approachDoor = door;
            approachCorner = corner;
            approachDetour = detour;
            approachUseWalk = useWalk;
            approachStartedAt = approachLastProgress = Time.time;
            approachDeadline = Time.time + 10f;
            approachBestDist = Vector3.Distance(actor.transform.position, door);
            approachInitialMove = inputs ? inputs.move : Vector2.zero;
            approachMoveReleased = approachInitialMove.sqrMagnitude < .01f;
            approachWasJump = inputs && inputs.jump;
            noticeUntil = 0;
            nextLabel = 0;
            return true;
        }

        static bool TryDirectOrCorner(Character actor, in NavBody body, Transform hull, Vector3 door, out bool detour, out Vector3 corner)
        {
            detour = false;
            corner = default;
            if (SkatCompanion.ClearApproach(actor, body, door))
                return true;
            float side = Mathf.Sign(hull.InverseTransformPoint(door).x);
            float end = Mathf.Sign(hull.InverseTransformPoint(actor.transform.position).z);
            float bestLen = float.PositiveInfinity;
            bool found = false;
            for (int i = 0; i < 2; i++)
            {
                float zSign = i == 0 ? end : -end;
                var via = hull.TransformPoint(side * 3f, -.5f, zSign * 4.25f);
                via.y = Mathf.Round(actor.transform.position.y);
                float len = Vector3.Distance(actor.transform.position, via) + Vector3.Distance(via, door);
                if (len >= bestLen) continue;
                if (!SkatCompanion.ClearApproach(actor, body, via) ||
                    !SkatCompanion.ClearApproach(actor, body, door, via)) continue;
                bestLen = len;
                corner = via;
                found = true;
            }
            detour = found;
            return found;
        }

        void TickApproach(Character actor)
        {
            if (!approachCraft || !approachCraft.isActiveAndEnabled || !approachSeat || !approachController ||
                !approachController.enabled || !approachSeat.HasApproachHold || approachCraft.Motor.Speed > 1.5f)
            {
                var failedCraft = approachCraft;
                var failedSeat = approachSeat;
                CancelApproach();
                if (failedCraft && failedCraft.Motor.Speed > 1.5f)
                    Message(EntryHint(Entry.Moving, failedSeat && failedSeat.IsDriver));
                else
                    Show(null);
                return;
            }

            if (WasApproachInterrupted(actor))
            {
                CancelApproach();
                Show(null);
                return;
            }

            if (approachSeat.IsDriver && approachCraft.Pilot.CanYield(actor))
                approachCraft.Pilot.YieldSeat();

            var check = approachSeat.CheckEntry(actor);
            if (check == Entry.Walk || (check == Entry.Climb && (actor.transform.position - approachDoor).sqrMagnitude <= 1.6f * 1.6f))
            {
                var target = approachSeat;
                CancelApproach();
                if (target.TryEnter(actor))
                {
                    Show(null);
                    return;
                }
            }

            bool driverYielding = approachSeat.IsDriver && (approachSeat.Exiting || approachCraft.Pilot.Leaving);
            if (approachSeat.Occupant && !driverYielding)
            {
                bool isDriver = approachSeat.IsDriver;
                CancelApproach();
                Message(EntryHint(Entry.Occupied, isDriver));
                return;
            }
            if (!driverYielding && !approachCraft.CanBoard(actor, approachSeat))
            {
                bool isDriver = approachSeat.IsDriver;
                CancelApproach();
                Message(EntryHint(check, isDriver));
                return;
            }
            if (Time.time >= approachDeadline)
            {
                CancelApproach();
                Message(T("Не удалось подойти к месту", "Cannot reach the seat"));
                return;
            }

            if (!approachUseWalk)
            {
                Vector3 waypoint = approachDetour ? approachCorner : approachDoor;
                if (!SkatCompanion.ClearApproach(actor, approachBody, waypoint))
                {
                    approachUseWalk = true;
                    approachWalk.Reset();
                }
                else
                {
                    Vector3 delta = waypoint - actor.transform.position;
                    delta.y = 0f;
                    float dist = delta.magnitude;
                    if (approachDetour && dist <= .65f)
                    {
                        approachDetour = false;
                        waypoint = approachDoor;
                        delta = waypoint - actor.transform.position;
                        delta.y = 0f;
                        dist = delta.magnitude;
                    }
                    if (!approachDetour && dist <= .55f)
                        approachController.SetAutoMove(Vector2.zero, false, false, 0f);
                    else if (dist > .06f)
                        approachController.SetAutoMove(new Vector2(delta.x, delta.z).normalized, true, false, dist);
                    else
                        approachController.SetAutoMove(Vector2.zero, false, false, 0f);
                }
            }

            if (approachUseWalk)
            {
                var step = approachWalk.Approach(approachSeat, actor, approachBody,
                    approachController.Grounded, approachController.CanAutoJump, out var entry);
                if (step.State == RouteState.Unreachable)
                {
                    CancelApproach();
                    Message(T("Не удалось подойти к месту", "Cannot reach the seat"));
                    return;
                }
                if (step.State == RouteState.Found)
                {
                    approachDoor = entry;
                    approachController.SetAutoMove(Vector2.zero, false, false, 0f);
                }
                else if (step.Direction == Vector2.zero)
                {
                    approachController.SetAutoMove(Vector2.zero, false, false, 0f);
                }
                else
                {
                    approachController.SetAutoMove(step.Direction, true, step.Jump, step.Limit);
                }
            }

            float remaining = Vector3.Distance(actor.transform.position, approachDoor);
            if (remaining < approachBestDist - .2f || (driverYielding && remaining <= 1.2f))
            {
                approachBestDist = remaining;
                approachLastProgress = Time.time;
            }
            else if (Time.time - approachLastProgress > 1.8f)
            {
                if (!approachUseWalk)
                {
                    approachUseWalk = true;
                    approachWalk.Reset();
                    approachLastProgress = Time.time;
                }
                else
                {
                    CancelApproach();
                    Message(T("Не удалось подойти к месту", "Cannot reach the seat"));
                    return;
                }
            }

            if (Time.time < noticeUntil) { Show(notice); return; }
            string cancelKey = approachSeat.IsDriver ? "E" : "F";
            if (driverYielding)
                Show(T("Водитель уступает место    ·    WASD / E   Отмена", "Driver stepping out    ·    WASD / E   Cancel"));
            else
                Show((approachSeat.IsDriver
                    ? T("Подход к месту водителя", "Approaching driver seat")
                    : T("Подход к месту оператора", "Approaching gunner seat")) +
                    T($"    ·    WASD / {cancelKey}   Отмена", $"    ·    WASD / {cancelKey}   Cancel"));
        }

        bool WasApproachInterrupted(Character actor)
        {
            Vector2 move = inputs ? inputs.move : Vector2.zero;
            if (!approachMoveReleased)
            {
                if (move.sqrMagnitude < .01f) approachMoveReleased = true;
                else if (Vector2.Dot(move.normalized, approachInitialMove.normalized) < .5f) return true;
            }
            else if (move.sqrMagnitude >= .01f)
            {
                return true;
            }
            bool jump = inputs && inputs.jump;
            if (!approachWasJump && jump) return true;
            if (!jump) approachWasJump = false;
            return (inputs && inputs.shoting) || actor.grenkaThrowing || Input.GetMouseButtonDown(1);
        }

        void CancelApproach()
        {
            approachWalk.Reset();
            if (approachController) approachController.ClearAutoMove();
            approachCraft = null;
            approachSeat = null;
            approachController = null;
        }

        static NavBody PlayerBody(Character actor, ThirdPersonController ctrl)
        {
            var cc = actor.characterController;
            var scale = actor.transform.lossyScale;
            return new NavBody
            {
                radius = cc.radius * Mathf.Max(scale.x, scale.z),
                height = cc.height * scale.y,
                step = cc.stepOffset,
                speed = ctrl.SprintSpeed,
                gravity = Mathf.Abs(ctrl.Gravity),
                jumpHeight = ctrl.JumpHeight
            };
        }

        static bool CanEnter(Entry entry) => entry == Entry.Walk || entry == Entry.Climb;

        static bool CanApproachReason(Entry entry) =>
            entry == Entry.TooFar || entry == Entry.OtherSide || entry == Entry.JumpCloser || entry == Entry.Obstructed;

        static bool CanShowApproachHint(SkatCraft craft, Character actor, VehicleSeat s, Entry entry) =>
            CanApproachReason(entry) && craft && s && s.HasApproachHold &&
            (s.IsDriver ? craft.Body.CanDrive : craft.Body.CanOperate) &&
            craft.Motor.Speed <= 1.5f && craft.CanBoard(actor, s);

        static string SeatHint(SkatCraft craft, Character actor, VehicleSeat s, Entry entry, bool driver)
        {
            var name = driver ? T("Водитель", "Driver") : T("Оператор", "Gunner");
            if (entry == Entry.Walk || entry == Entry.Climb)
                return (driver ? "E    " : "F    ") + name + "    ·    " +
                    (entry == Entry.Climb ? T("Подтянуться", "Climb aboard") : T("Сесть", "Board"));
            if (CanShowApproachHint(craft, actor, s, entry))
                return (driver ? "E    " : "F    ") + name + "    ·    " + T("Подойти и сесть", "Walk & board");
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
                lastCameraFrame == Time.frameCount || SkatCraft.InputBlocked || GameManager.IsPlayerInputBlocked) return;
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
