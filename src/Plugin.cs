using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.AI;

namespace CinderiaMilfy
{
    [BepInPlugin("local.cinderia.milfy", "Cinderia Milfy Companion", "0.1.1")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private GameObject companion;
        private Component hero;
        private Renderer heroRenderer;
        private float nextAlignmentLog;
        private bool respawnPending,sceneChecked;
        private int sceneId,heroId;
        private float retry;

        private void Awake()
        {
            Logger.LogInfo("CinderiaMilfyCompanion 0.1.1: HP 60, damage x2, F7 inventory, F8 handoff");
            try { GameApi.Install(); }
            catch(Exception ex) { Logger.LogWarning("Milfy follow only: "+ex); }
        }

        private void Clear()
        {
            if(companion) { companion.SetActive(false); Destroy(companion); }
            companion=null;
            hero=null;
            heroRenderer=null;
        }

        private void OnDestroy() => Clear();

        private void Update()
        {
            try
            {
                var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                if(sceneId!=scene.handle || !sceneChecked)
                {
                    sceneChecked=true;
                    sceneId=scene.handle;
                    heroId=-1;
                }
                // Player checks gameplay and menu flags even when a scene is reused.
                var current=scene.isLoaded ? GameApi.Player() : null;
                int id=current ? current.GetInstanceID() : 0;
                if(id!=heroId){ heroId=id; Logger.LogInfo($"Milfy scene {scene.name} hero={id}"); }
                if(!current || current!=hero || (companion && (!companion.activeSelf || companion.scene!=scene)))
                {
                    if(!ReferenceEquals(hero,null) && (!current || current!=hero)) respawnPending=true;
                    Clear();
                    retry=0;
                }
                if(!current || Time.unscaledTime<retry) return;
                hero=current;
                if(!companion)
                {
                    Spawn(current);
                    if(companion && !companion.GetComponentInChildren<Visual>()) Clear();
                    if(!companion)
                    {
                        hero=current;
                        retry=Time.unscaledTime+1;
                        return;
                    }
                    if(respawnPending) Debug.Log("Milfy respawned after hero death");
                    respawnPending=false;
                }
                else if(Input.GetKeyDown(KeyCode.F9) || (!heroRenderer && Time.time>=nextAlignmentLog))
                    AlignCompanionToHero("realign",true);
            }
            catch(Exception ex){ Clear(); GameApi.Warn(ex); }
        }

        private void Spawn(Component target)
        {
            try
            {
                var position = NextToHero(target);
                var referenceRenderer = target != null ? FindReferenceRenderer(target) : null;

                companion = new GameObject("Milfy.Companion");
                companion.transform.position = position;
                companion.transform.rotation = Quaternion.identity;

                var brain = companion.AddComponent<CompanionBrain>();
                brain.Target = target != null ? target.gameObject : null;

                brain.Player=(MonoBehaviour)target;
                var assets = new System.Collections.Generic.Dictionary<string, byte[]>();
                var names = new[] { "idle.png", "cast.png", "hurt.png", "pickup.png", "give.png", "carry.png", "attack.png", "dodge.png", "down.png", "walk.png", "run.png",
                    "idle_down.png", "idle_up.png", "idle_left.png", "idle_right.png", "idle_downleft.png", "idle_downright.png", "idle_upleft.png", "idle_upright.png",
                    "walk_down.png", "walk_up.png", "walk_left.png", "walk_right.png", "walk_downleft.png", "walk_downright.png", "walk_upleft.png", "walk_upright.png",
                    "run_down.png", "run_up.png", "run_left.png", "run_right.png", "run_downleft.png", "run_downright.png", "run_upleft.png", "run_upright.png" };
                foreach (var name in names) assets[name] = ModInbox.AssetBytes(name, Logger);
                if (assets["idle.png"] == null)
                {
                    assets["idle.png"] = ModInbox.AssetBytes("milfy_sheet.png", Logger);
                    assets["walk.png"] = assets["idle.png"];
                    assets["run.png"] = assets["idle.png"];
                }
                if (assets["idle.png"] == null)
                {
                    Logger.LogError("Milfy spawn aborted: animation PNGs were not found in a Mods ZIP");
                    return;
                }

                var visual = Visual.Build(companion.transform, assets, referenceRenderer, Logger.LogInfo, Logger.LogError);
                if (visual == null)
                {
                    Clear();
                    Logger.LogError("Milfy spawn aborted: Visual.Build returned null");
                    return;
                }

                if (referenceRenderer != null)
                {
                    var layer = referenceRenderer.gameObject.layer;
                    companion.layer = layer;
                    visual.gameObject.layer = layer;
                    Logger.LogInfo($"Milfy copied hero render layer={layer} ({LayerMask.LayerToName(layer)})");
                }

                AlignCompanionToHero("spawn",true);
            }
            catch (Exception ex)
            {
                Clear();
                Logger.LogError($"Milfy spawn exception: {ex}");
            }
        }

        private void TeleportNextToHero(string reason, Component target)
        {
            AlignCompanionToHero(reason, true);
        }

        private void AlignCompanionToHero(string reason, bool forceLog)
        {
            if (companion == null)
            {
                Logger.LogInfo($"Milfy {reason}: companion is not built yet");
                return;
            }

            var brain = companion.GetComponent<CompanionBrain>();
            if (brain != null)
            {
                brain.Target = hero != null ? hero.gameObject : null;
            }

            if (hero == null || !hero.gameObject.activeInHierarchy)
            {
                heroRenderer = null;

                return;
            }

            var visual = companion.GetComponentInChildren<Visual>(true);
            if (visual == null)
            {
                Logger.LogError($"Milfy {reason}: visual is missing");
                return;
            }

            var reference = FindReferenceRenderer(hero);
            if (reference == null)
            {
                if (forceLog || Time.time >= nextAlignmentLog)
                {
                    nextAlignmentLog = Time.time + .5f;
                    Logger.LogInfo($"Milfy alignment pending: hero='{hero.name}' pos={hero.transform.position}, " +
                        "renderer=null, Milfy remains visible at its last gameplay position");
                }

                return;
            }

            heroRenderer = reference;
            SetLayerRecursively(companion, reference.gameObject.layer);
            visual.AlignTo(reference, Logger.LogInfo);
            visual.FaceCamera(Camera.main);

            var heroBounds = reference.bounds;
            var milfyBounds = visual.RendererBounds;
            var sideOffset = Mathf.Max(heroBounds.size.y * .6f,
                heroBounds.size.x * .5f + milfyBounds.size.x * .5f + .05f);

            // Cinderia's gameplay plane uses X/Y for the upright character and Z for
            // depth. Keep the Z plane identical to the hero and separate only on X.
            var destination = hero.transform.position;
            destination.x += sideOffset;

            // Sprite pivot is at its feet. Match the live Spine renderer's ground line
            // after scaling/billboarding so the background cannot cover Milfy's feet.
            destination.y += heroBounds.min.y - milfyBounds.min.y;
            destination.z = hero.transform.position.z;

            var agent = companion.GetComponent<NavMeshAgent>();
            if (agent != null && agent.isOnNavMesh)
            {
                agent.Warp(destination);
            }
            else
            {
                companion.transform.position = destination;
            }

            if (forceLog || Time.time >= nextAlignmentLog)
            {
                nextAlignmentLog = Time.time + .5f;
                var camera = Camera.main;
                var cameraInfo = camera == null
                    ? "camera=null"
                    : $"camera=pos:{camera.transform.position}, orthographic:{camera.orthographic}, " +
                      $"orthoSize:{camera.orthographicSize:0.###}, cullingMask:{camera.cullingMask}, " +
                      $"clip:{camera.nearClipPlane:0.###}/{camera.farClipPlane:0.###}";
                Logger.LogInfo($"Milfy aligned ({reason}): hero='{hero.name}' heroPos={hero.transform.position}, " +
                    $"heroRenderer={reference.GetType().FullName} '{reference.gameObject.name}', heroBounds={heroBounds}, " +
                    $"heroRendererEnabled={reference.enabled}, heroObjectActive={reference.gameObject.activeInHierarchy}, " +
                    $"milfyPos={companion.transform.position}, scale={visual.transform.lossyScale}, " +
                    $"layer={reference.gameObject.layer} ({LayerMask.LayerToName(reference.gameObject.layer)}), " +
                    $"sorting={visual.SortingLayerName}/{visual.SortingOrder}, milfyBounds={visual.RendererBounds}, {cameraInfo}");
            }
        }

        private static Vector3 NextToHero(Component target)
        {
            var direction = target.transform.forward;
            direction.y = 0f;
            if (direction.sqrMagnitude < .01f)
            {
                direction = Vector3.back;
            }

            var destination = target.transform.position - direction.normalized * 1.4f;
            NavMeshHit hit;
            if (NavMesh.SamplePosition(destination, out hit, 2f, NavMesh.AllAreas))
            {
                destination = hit.position;
            }

            destination.y = target.transform.position.y;
            return destination;
        }

        private static Renderer FindReferenceRenderer(Component target)
        {
            var directRenderer = GameApi.Read(target,"_renderer") as Renderer;
            if (directRenderer != null)
            {
                return directRenderer;
            }

            var animation = GameApi.Read(target,"animation") as Component;
            var animationRenderer = animation != null
                ? animation.GetComponentsInChildren<Renderer>(true).FirstOrDefault(x => x != null)
                : null;
            if (animationRenderer != null)
            {
                return animationRenderer;
            }

            var renderers = target.GetComponentsInChildren<Renderer>(true);
            return renderers.FirstOrDefault(x => x != null && x.enabled && x.gameObject.activeInHierarchy) ??
                renderers.FirstOrDefault(x => x != null && x.enabled) ?? renderers.FirstOrDefault();
        }

        private static void SetLayerRecursively(GameObject value, int layer)
        {
            if (value == null)
            {
                return;
            }

            value.layer = layer;
            foreach (Transform child in value.transform)
            {
                SetLayerRecursively(child.gameObject, layer);
            }
        }

        private static string Describe(Component value)
        {
            return value == null ? "null" : $"{value.GetType().FullName} '{value.name}' at {value.transform.position}";
        }

    }

    public sealed partial class CompanionBrain : MonoBehaviour
    {
        public GameObject Target;
        internal MonoBehaviour Player;
        private Vector3 last;
        private float elapsed;
        private Vector3 lastVelocity;
        private string lastFacing = "down";
        private Vector3 followVelocity;
        private string loggedState = "idle";
        private string loggedDirection = "down";
        private float nextVisualLog;

        private void Awake()
        {
            health=MaxHp;
            last = transform.position;
        }

        private void Update()
        {
            if (Target && Player && Input.GetKeyDown(KeyCode.F7))
            {
                inventoryOpen = !inventoryOpen;
                Debug.Log(inventoryOpen ? "Milfy inventory opened" : "Milfy inventory closed");
            }
            try
            {
                if(health<=0) { Recover(); return; }
                if(Target && Player && Time.deltaTime>0) Move();
            }
            catch(Exception ex){ Fail(ex); }
        }

        private bool inventoryOpen;
        private GUIStyle inventoryLabel;
        private Vector2 scroll;

        private void OnGUI()
        {
            if (!inventoryOpen || !Target || !Player) return;
            if (inventoryLabel == null)
            {
                inventoryLabel = new GUIStyle(GUI.skin.label) { fontSize = 17, wordWrap = false, richText = false };
                inventoryLabel.normal.textColor = Color.white;
            }
            const float width = 454, row = 25;
            float content = Mathf.Max(1, cargo.Slots) * row;
            float visible = Mathf.Min(content, Mathf.Max(row, Screen.height - 140));
            GUI.depth = -100;
            GUI.BeginGroup(new Rect((Screen.width-width)/2, (Screen.height-visible-110)/2, width, visible+110));
            GUI.Box(new Rect(0, 0, width, visible+110), "");
            GUI.Label(new Rect(16, 10, 260, row), "Инвентарь Милфи", inventoryLabel);
            GUI.Label(new Rect(315, 10, 130, row), $"HP {Health:0.#}/{MaxHealth}", inventoryLabel);
            scroll = GUI.BeginScrollView(new Rect(16, 44, width-32, visible), scroll, new Rect(0, 0, width-56, content));
            if (!cargo.Loaded) GUI.Label(new Rect(0, 0, 200, row), "пусто", inventoryLabel);
            for (int i = 0; i < cargo.Slots; i++)
            {
                GUI.Label(new Rect(0, i*row, 308, row), cargo.ItemName(i), inventoryLabel);
                GUI.Label(new Rect(310, i*row, 88, row), $"× {cargo.Quantity(i)}", inventoryLabel);
            }
            GUI.EndScrollView();
            GUI.Label(new Rect(16, 60+visible, width-32, row), "F7 — закрыть, F8 — отдать предметы герою", inventoryLabel);
            GUI.EndGroup();
        }

        private void Move()
        {
            var targetTransform = Target.transform;
            var offset = -targetTransform.forward * 1.3f + targetTransform.right * .45f;
            var goal = targetTransform.position + offset;
            float stop=.95f;
            bool locked=false;
            try { locked=Decide(ref goal,ref stop); }
            catch(Exception ex) { Fail(ex); }
            var delta = goal - transform.position;
            delta.y = 0f;
            var distance = delta.magnitude;
            if (locked) followVelocity=Vector3.zero;
            else if ((transform.position - targetTransform.position).sqrMagnitude > 625f)
            {
                var warp = goal;
                NavMeshHit hit;
                if (NavMesh.SamplePosition(warp, out hit, 2f, NavMesh.AllAreas)) warp = hit.position;
                transform.position = warp;
                followVelocity = Vector3.zero;
                Debug.Log($"CinderiaMilfyCompanion: snap after large hero displacement ({distance:0.0}m)");
            }
            else
            {
                var desiredSpeed = Mathf.Clamp((distance - stop) * 4.5f, 0f, 5.5f);
                var desiredVelocity = distance > stop+.05f ? delta.normalized * desiredSpeed : Vector3.zero;
                var acceleration = desiredVelocity.sqrMagnitude > followVelocity.sqrMagnitude ? 11f : 15f;
                followVelocity = Vector3.MoveTowards(followVelocity, desiredVelocity, acceleration * Time.deltaTime);
                var next = transform.position + followVelocity * Time.deltaTime;
                next.y = targetTransform.position.y;
                transform.position = next;
            }

            elapsed += Time.deltaTime;
            var velocity = (transform.position - last) / Mathf.Max(.001f, Time.deltaTime);
            last = transform.position;
            lastVelocity = Vector3.Lerp(lastVelocity, velocity, 1f - Mathf.Exp(-10f * Time.deltaTime));
            var speed = new Vector2(lastVelocity.x, lastVelocity.z).magnitude;
            var state = speed < .12f ? "idle" : (speed < 3.2f ? "walk" : "run");
            if (speed >= .12f) lastFacing = Direction(lastVelocity);
            var direction = lastFacing;
            if ((state != loggedState || direction != loggedDirection) && Time.time >= nextVisualLog)
            {
                loggedState = state;
                loggedDirection = direction;
                nextVisualLog = Time.time + 2f;
                Debug.Log($"CinderiaMilfyCompanion: movement state {state}, direction {direction}");
            }
            var visual = GetComponentInChildren<Visual>();
            if (visual != null)
            {
                visual.FaceCamera(Camera.main);
                visual.Tick(lastVelocity, direction, elapsed);
                visual.Show(action ?? (cargo.Loaded ? "carry" : null),action==null ?
                    Mathf.Repeat(elapsed*1.75f,1) : Progress, left,cargo);
            }
        }

        private static string Direction(Vector3 velocity)
        {
            var planar = new Vector3(velocity.x, 0f, velocity.z);
            if (planar.magnitude < .12f) return "down";
            var camera = Camera.main;
            var right = Vector3.right;
            var up = Vector3.forward;
            if (camera != null)
            {
                right = Vector3.ProjectOnPlane(camera.transform.right, Vector3.up).normalized;
                up = Vector3.ProjectOnPlane(camera.transform.up, Vector3.up).normalized;
                if (right.sqrMagnitude < .01f) right = Vector3.right;
                if (up.sqrMagnitude < .01f) up = Vector3.forward;
            }
            var x = Vector3.Dot(planar, right);
            var z = Vector3.Dot(planar, up);
            var ax = Mathf.Abs(x); var az = Mathf.Abs(z);
            var horizontal = ax > .45f * az;
            var vertical = az > .45f * ax;
            if (horizontal && vertical) return z >= 0 ? (x >= 0 ? "upright" : "upleft") : (x >= 0 ? "downright" : "downleft");
            return horizontal ? (x >= 0f ? "right" : "left") : (z >= 0f ? "up" : "down");
        }
    }

    sealed class Visual : MonoBehaviour
    {
        private SpriteRenderer renderer;
        private SpriteRenderer fadeRenderer;
        private SpriteRenderer shadow;
        private readonly System.Collections.Generic.Dictionary<string, Sprite[]> animations = new System.Collections.Generic.Dictionary<string, Sprite[]>();
        private string state = "idle";
        private bool idleFlip;
        private string fadingFrom;
        private float fade;
        private float nextFrame;
        private int frameIndex;
        private int baseSortingOrder;

        public Bounds RendererBounds => renderer != null ? renderer.bounds : new Bounds(transform.position, Vector3.zero);
        public string SortingLayerName => renderer != null ? renderer.sortingLayerName : "null";
        public int SortingOrder => renderer != null ? renderer.sortingOrder : 0;

        public static Visual Build(Transform parent, System.Collections.Generic.Dictionary<string, byte[]> data, Renderer reference, Action<string> log, Action<string> error)
        {
            try
            {
                var visualObject = new GameObject("Milfy.2DVisual");
                visualObject.transform.SetParent(parent, false);
                visualObject.transform.localPosition = new Vector3(0f, .02f, 0f);
                var visual = visualObject.AddComponent<Visual>();
                visual.Load(data, reference, log);

                var shadowObject = new GameObject("Milfy.Shadow");
                shadowObject.transform.SetParent(parent, false);
                shadowObject.transform.localPosition = new Vector3(0f, .01f, 0f);
                shadowObject.transform.localScale = new Vector3(.75f, .22f, 1f);
                visual.shadow = shadowObject.AddComponent<SpriteRenderer>();
                visual.shadow.sprite = visual.Shadow();
                visual.shadow.color = new Color(0f, 0f, 0f, .34f);
                visual.shadow.sortingLayerID = visual.renderer.sortingLayerID;
                visual.shadow.sortingOrder = visual.baseSortingOrder - 1;
                visual.shadow.gameObject.layer = reference != null ? reference.gameObject.layer : visualObject.layer;
                return visual;
            }
            catch (Exception ex)
            {
                error($"Milfy visual build exception: {ex}");
                return null;
            }
        }

        private void Load(System.Collections.Generic.Dictionary<string, byte[]> data, Renderer reference, Action<string> log)
        {
            foreach (var pair in data)
            {
                if (pair.Value == null) continue;
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!texture.LoadImage(pair.Value)) throw new InvalidDataException("Texture2D.LoadImage returned false");
                texture.filterMode = texture.height > 96 ? FilterMode.Bilinear : FilterMode.Point;
                var frameWidth = texture.height;
                // Keep the original 96 px / 80 PPU frame size at every resolution.
                float pixelsPerUnit = frameWidth * (80f / 96f);
                var count = Mathf.Max(1, texture.width / Mathf.Max(1, frameWidth));
                var frames = new Sprite[count];
                for (var index = 0; index < count; index++) frames[index] = Sprite.Create(texture, new Rect(index * frameWidth, 0, frameWidth, texture.height), new Vector2(.5f, 0f), pixelsPerUnit);
                animations[pair.Key.Replace(".png", "")] = frames;
                log($"Milfy animation loaded {pair.Key}: {count} frames");
            }

            foreach (var mode in new[] { "walk", "run" })
            {
                if (!animations.ContainsKey(mode)) continue;
                foreach (var direction in new[] { "down", "up", "left", "right", "downleft", "downright", "upleft", "upright" })
                {
                    var key = mode + "_" + direction;
                    if (!animations.ContainsKey(key))
                    {
                        animations[key] = animations[mode];
                        log($"Milfy warning: missing {key}.png; using {mode}.png fallback");
                    }
                }
            }

            renderer = gameObject.AddComponent<SpriteRenderer>();
            renderer.sprite = animations["idle"][0];
            renderer.color = Color.white;

            renderer.sortingLayerID = SortingLayer.NameToID("Default");
            baseSortingOrder = 100;
            renderer.sortingOrder = baseSortingOrder;
            var fadeObject = new GameObject("Milfy.AnimationCrossfade");
            fadeObject.transform.SetParent(transform, false);
            fadeRenderer = fadeObject.AddComponent<SpriteRenderer>();
            fadeRenderer.enabled = false;
            fadeRenderer.sortingLayerID = renderer.sortingLayerID;
            fadeRenderer.sortingOrder = baseSortingOrder - 1;
            if (reference != null)
            {
                AlignTo(reference, log);
            }

            log($"Milfy animations ready: {string.Join(", ", animations.Keys.ToArray())}");
        }

        public void AlignTo(Renderer reference, Action<string> log)
        {
            if (reference == null || renderer == null)
            {
                return;
            }

            renderer.sortingLayerID = reference.sortingLayerID;
            baseSortingOrder = reference.sortingOrder + 1;
            renderer.sortingOrder = baseSortingOrder;
            if (fadeRenderer != null) { fadeRenderer.sortingLayerID = reference.sortingLayerID; fadeRenderer.sortingOrder = baseSortingOrder - 1; }
            renderer.enabled = true;
            gameObject.layer = reference.gameObject.layer;
            if (shadow != null)
            {
                shadow.sortingLayerID = reference.sortingLayerID;
                shadow.sortingOrder = baseSortingOrder - 1;
                shadow.gameObject.layer = reference.gameObject.layer;
            }

            var heroHeight = reference.bounds.size.y;
            if (heroHeight < .05f)
            {
                heroHeight = Mathf.Max(reference.bounds.size.x, reference.bounds.size.z);
            }

            var spriteHeight = renderer.sprite != null ? renderer.sprite.bounds.size.y : 0f;
            if (heroHeight > .05f && spriteHeight > .001f)
            {
                var scale = Mathf.Clamp(heroHeight / spriteHeight, .25f, 5f);
                transform.localScale = Vector3.one * scale;
            }

            var spriteReference = reference as SpriteRenderer;
            if (spriteReference != null && spriteReference.sharedMaterial != null)
            {
                renderer.sharedMaterial = spriteReference.sharedMaterial;
            }
        }

        public void FaceCamera(Camera camera)
        {
            if (camera == null)
            {
                return;
            }

            var forward = -camera.transform.forward;
            if (forward.sqrMagnitude < .001f)
            {
                return;
            }

            transform.rotation = Quaternion.LookRotation(forward.normalized, camera.transform.up);
        }

        private Sprite Shadow()
        {
            var texture = new Texture2D(32, 16, TextureFormat.RGBA32, false);
            for (var y = 0; y < 16; y++)
            {
                for (var x = 0; x < 32; x++)
                {
                    var alpha = Mathf.Clamp01(1f - Mathf.Pow((x - 15.5f) / 15.5f, 2f) - Mathf.Pow((y - 7.5f) / 7.5f, 2f)) * .8f;
                    texture.SetPixel(x, y, new Color(0f, 0f, 0f, alpha));
                }
            }

            texture.Apply();
            texture.filterMode = FilterMode.Point;
            return Sprite.Create(texture, new Rect(0, 0, 32, 16), new Vector2(.5f, .5f), 80f);
        }

        readonly System.Collections.Generic.Dictionary<(string,string),string> movementKeys=new System.Collections.Generic.Dictionary<(string,string),string>();
        public void Tick(Vector3 velocity, string direction, float time)
        {
            if (renderer == null)
            {
                return;
            }

            var speed = new Vector2(velocity.x, velocity.z).magnitude;

            var next = state;
            if (speed < .2f) next = "idle"; else if (speed < 1.8f) next = "walk"; else next = "run";
            if(!movementKeys.TryGetValue((next,direction),out var animation))
                movementKeys[(next,direction)]=animation=next+"_"+direction;
            if (!animations.ContainsKey(animation)) animation = next == "idle" ? "idle" : (animations.ContainsKey(next) ? next : "idle");
            if (animation != state && animations.ContainsKey(animation))
            {
                if (fadeRenderer != null) fadeRenderer.flipX = idleFlip;
                fadingFrom = state;
                state = animation;
                fade = 0f;
                frameIndex = 0;
                nextFrame = time;
            }
            idleFlip = next == "idle" && state == "idle" &&
                (direction == "left" || direction == "upleft" || direction == "downleft");
            renderer.flipX = idleFlip;
            fade = Mathf.Clamp01(fade + Time.deltaTime / .15f);
            if (fadeRenderer != null && fadingFrom != null && animations.ContainsKey(fadingFrom) && fade < 1f)
            {
                fadeRenderer.enabled = true;
                fadeRenderer.sprite = animations[fadingFrom][frameIndex % animations[fadingFrom].Length];
                fadeRenderer.color = new Color(1f, 1f, 1f, 1f - fade);
                renderer.color = new Color(1f, 1f, 1f, fade);
            }
            else { if (fadeRenderer != null) fadeRenderer.enabled = false; renderer.color = Color.white; }
            if (speed > .15f)
            {
                var interval = 1f / (state == "run" ? 14f : Mathf.Lerp(6f, 10f, Mathf.Clamp01(speed / 1.8f)));
                if (time > nextFrame)
                {
                    nextFrame = time + interval;
                    frameIndex = (frameIndex + 1) % animations[state].Length;
                    renderer.sprite = animations[state][frameIndex];
                }
            }
            else
            {
                frameIndex = Mathf.FloorToInt(time*3f) % animations[state].Length;
            }

            renderer.sprite=animations[state][frameIndex % animations[state].Length];
            renderer.sortingOrder = baseSortingOrder;
        }

        CompanionBrain owner;
        Sprite barSprite;
        SpriteRenderer barBack, barFill;

        SpriteRenderer BarPart(string part)
        {
            var piece = new GameObject(part).AddComponent<SpriteRenderer>();
            piece.transform.SetParent(transform, false);
            piece.sprite = barSprite;
            return piece;
        }

        void LateUpdate()
        {
            if (!renderer || !renderer.sprite) return;
            if (!owner) owner = GetComponentInParent<CompanionBrain>();
            if (!owner) return;
            if (!barSprite)
            {
                var pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                pixel.SetPixel(0, 0, Color.white);
                pixel.Apply();
                barSprite = Sprite.Create(pixel, new Rect(0, 0, 1, 1), new Vector2(.5f, .5f), 1f);
                barBack = BarPart("Milfy.HP");
                barBack.color = new Color(.07f, .04f, .06f);
                barFill = BarPart("Milfy.Health");
            }
            barBack.enabled = barFill.enabled = renderer.enabled;
            barBack.gameObject.layer = barFill.gameObject.layer = gameObject.layer;
            barBack.sortingLayerID = barFill.sortingLayerID = renderer.sortingLayerID;
            barBack.sortingOrder = baseSortingOrder + 2;
            barFill.sortingOrder = baseSortingOrder + 3;
            float hp = Mathf.Clamp01(owner.Health / owner.MaxHealth);
            float y = renderer.sprite.rect.height / renderer.sprite.pixelsPerUnit + .045f;
            barBack.transform.localPosition = new Vector3(0, y, 0);
            barBack.transform.localScale = new Vector3(.66f, .082f, 1);
            barFill.transform.localPosition = new Vector3(.31f*(1-hp), y, 0);
            barFill.transform.localScale = new Vector3(.62f*hp, .05f, 1);
            barFill.color = Color.Lerp(Color.red, Color.green, hp);
        }

        SpriteRenderer held;
        Sprite token;
        internal void Show(string key,float t,bool left,Cargo cargo)
        {
            if(!renderer || !fadeRenderer) return;

            if(held) held.enabled=false;
            if(key==null || !animations.TryGetValue(key,out var frames)) return;
            if (key != "carry" || !state.StartsWith("idle", StringComparison.Ordinal))
            {
                fadeRenderer.enabled=false;
                renderer.sprite=frames[Mathf.Min(frames.Length-1,(int)(t*frames.Length))];
                renderer.flipX=left && key!="carry";
                renderer.color=key=="hurt" && t<.32f ? new Color(1,.32f,.35f) : Color.white;
            }
            if(!cargo.Loaded || (key!="pickup" && key!="carry" && key!="give")) return;
            if(!held)
            {
                held=new GameObject("Milfy.Item").AddComponent<SpriteRenderer>();
                held.transform.SetParent(transform,false);
                token=Shadow();
            }
            held.enabled=true;
            held.gameObject.layer=gameObject.layer;
            held.sortingLayerID=renderer.sortingLayerID;
            held.sortingOrder=baseSortingOrder+2;
            held.sprite=cargo.Icon ? cargo.Icon : token;
            held.color=cargo.Icon ? Color.white : Color.HSVToRGB(((cargo.Label ?? "").GetHashCode()&255)/256f,.65f,1);
            float lift=key=="pickup" ? Mathf.SmoothStep(0,1,(t-.4f)/.48f) : 1;
            float side=key=="carry" ? .08f : (left ? -1 : 1)*(key=="give" ?
                Mathf.Lerp(.08f,.34f,Mathf.Clamp01(t*2.3f)) : Mathf.Lerp(.26f,.08f,lift));
            var size=held.sprite.bounds.size;
            float scale=.26f/Mathf.Max(.01f,Mathf.Max(size.x,size.y));
            held.transform.localScale=Vector3.one*scale;
            held.transform.localPosition=new Vector3(side,.105f+.445f*lift+
                (key=="carry" ? .028f*Mathf.Abs(Mathf.Sin(6.283f*t)) : 0),-.02f)-held.sprite.bounds.center*scale;
        }

        private void OnDestroy()
        {
            foreach(var frames in animations.Values.Distinct())
            {
                if(frames.Length>0 && frames[0]) Destroy(frames[0].texture);
                foreach(var frame in frames) if(frame) Destroy(frame);
            }
            if(barSprite){Destroy(barSprite.texture); Destroy(barSprite);}
            if(token){Destroy(token.texture); Destroy(token);}
            if(shadow && shadow.sprite){Destroy(shadow.sprite.texture); Destroy(shadow.sprite);}
        }
    }

    static class ModInbox
    {
        public static byte[] AssetBytes(string name, ManualLogSource log)
        {
            var directory = Path.Combine(Paths.GameRootPath, "Mods");
            try
            {
                if (!Directory.Exists(directory))
                {
                    log.LogError($"Milfy Mods directory does not exist: {directory}");
                    return null;
                }

                foreach (var zipPath in Directory.GetFiles(directory, "*.zip").OrderByDescending(p => string.Equals(Path.GetFileName(p),"CinderiaMilfyCompanion.zip",StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        using (var archive = ZipFile.OpenRead(zipPath))
                        {
                            if(archive.GetEntry("CinderiaMilfyCompanion.dll")==null) continue;
                            var entry = archive.GetEntry(name);
                            if (entry == null)
                            {
                                continue;
                            }

                            using (var input = entry.Open())
                            using (var output = new MemoryStream())
                            {
                                input.CopyTo(output);
                                var bytes = output.ToArray();
                                log.LogInfo($"Milfy asset loaded from {Path.GetFileName(zipPath)}: {name}, {bytes.Length} bytes");
                                return bytes;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        log.LogError($"Milfy ZIP read failed for {zipPath}: {ex}");
                    }
                }
            }
            catch (Exception ex)
            {
                log.LogError($"Milfy asset scan failed for {directory}: {ex}");
            }

            return null;
        }


    }
}
