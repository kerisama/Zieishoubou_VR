using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRTraining.MVP
{
    public sealed class TrainingStation : MonoBehaviour
    {
        public string Key { get; private set; }
        public string DisplayName { get; private set; }
        public Vector3 InteractionPoint => transform.position;

        Renderer[] renderers;
        Color baseColor;
        bool highlighted;

        public void Initialize(string key, string displayName, Color color)
        {
            Key = key;
            DisplayName = displayName;
            baseColor = color;
            renderers = GetComponentsInChildren<Renderer>();
            ApplyColor(color);
        }

        public void SetHighlighted(bool value)
        {
            if (highlighted == value) return;
            highlighted = value;
            ApplyColor(value ? Color.Lerp(baseColor, Color.white, 0.65f) : baseColor);
        }

        void ApplyColor(Color color)
        {
            if (renderers == null) return;
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null && renderers[i].material != null)
                {
                    renderers[i].material.color = color;
                }
            }
        }
    }

    public sealed class BillboardLabel : MonoBehaviour
    {
        Transform cameraTransform;

        void LateUpdate()
        {
            if (cameraTransform == null && Camera.main != null)
            {
                cameraTransform = Camera.main.transform;
            }

            if (cameraTransform == null) return;
            Vector3 direction = transform.position - cameraTransform.position;
            direction.y = 0f;
            if (direction.sqrMagnitude > 0.001f)
            {
                transform.rotation = Quaternion.LookRotation(direction.normalized, Vector3.up);
            }
        }
    }

    public sealed class TrainingWorld
    {
        public readonly Dictionary<string, TrainingStation> Stations =
            new Dictionary<string, TrainingStation>();
        public readonly Dictionary<TrainingRole, Vector3> PlayerSpawns =
            new Dictionary<TrainingRole, Vector3>();
        public readonly List<Vector3> CustomerSpawns1F = new List<Vector3>();
        public readonly List<Vector3> CustomerSpawns2F = new List<Vector3>();
        public Transform FireRoot;
        public Transform FlameVisual;
        public Transform SmokeVisual;
        public Transform CustomerRoot;
        public Transform EmployeeRoot;
        public Vector3 WestStairTop;
        public Vector3 WestStairBottom;
        public Vector3 WestAssembly;
        public Vector3 FrontExit;
        public Vector3 EastStairTop;

        public TrainingStation GetStation(string key)
        {
            return Stations.TryGetValue(key, out TrainingStation station) ? station : null;
        }
    }

    public static class TrainingWorldBuilder
    {
        const float UpperFloorY = 4f;
        static Font japaneseFont;

        public static Font JapaneseFont
        {
            get
            {
                if (japaneseFont == null)
                {
                    japaneseFont = Font.CreateDynamicFontFromOSFont(
                        new[] { "Yu Gothic UI", "Yu Gothic", "Meiryo", "MS Gothic", "Arial" },
                        48);
                }

                return japaneseFont;
            }
        }

        public static TrainingWorld Build(Transform parent)
        {
            return Build(parent, ScenarioData.CreateDefault());
        }

        public static TrainingWorld Build(Transform parent, ScenarioData scenario)
        {
            scenario = scenario ?? ScenarioData.CreateDefault();
            var world = new TrainingWorld();
            var worldRoot = new GameObject("S01_Supermarket").transform;
            worldRoot.SetParent(parent, false);

            CreateLighting(worldRoot);
            CreateBuilding(worldRoot);
            CreateShelves(worldRoot);
            CreateStations(worldRoot, world);
            CreateFire(worldRoot, world, scenario);
            CreateCustomerSpawns(world);

            world.CustomerRoot = new GameObject("Customers").transform;
            world.CustomerRoot.SetParent(worldRoot, false);
            world.EmployeeRoot = new GameObject("EmployeeNPCs").transform;
            world.EmployeeRoot.SetParent(worldRoot, false);

            world.PlayerSpawns[TrainingRole.Reporter] = new Vector3(-10f, UpperFloorY + 0.08f, 6.5f);
            world.PlayerSpawns[TrainingRole.Firefighter] = new Vector3(4f, UpperFloorY + 0.08f, 5.5f);
            world.PlayerSpawns[TrainingRole.EvacuationGuide] = new Vector3(1f, UpperFloorY + 0.08f, 0f);
            return world;
        }

        static void CreateLighting(Transform parent)
        {
            var lightObject = new GameObject("Directional Light");
            lightObject.transform.SetParent(parent, false);
            lightObject.transform.rotation = Quaternion.Euler(48f, -32f, 0f);
            Light light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.35f;
            light.color = new Color(1f, 0.96f, 0.88f);
            light.shadows = LightShadows.Soft;

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.42f, 0.48f, 0.58f);
            RenderSettings.ambientEquatorColor = new Color(0.24f, 0.27f, 0.31f);
            RenderSettings.ambientGroundColor = new Color(0.12f, 0.13f, 0.15f);
            RenderSettings.fog = true;
            RenderSettings.fogColor = new Color(0.62f, 0.67f, 0.7f);
            RenderSettings.fogDensity = 0.006f;
        }

        static void CreateBuilding(Transform parent)
        {
            Color concrete = new Color(0.67f, 0.69f, 0.7f);
            Color upperFloor = new Color(0.78f, 0.79f, 0.75f);
            Color wall = new Color(0.86f, 0.87f, 0.82f);
            CreateBox("1F Floor", parent, new Vector3(0f, -0.25f, 0f), new Vector3(34f, 0.5f, 26f), concrete);
            CreateBox("2F Floor", parent, new Vector3(0f, 3.75f, 2f), new Vector3(34f, 0.5f, 22f), upperFloor);

            CreateBox("1F Back Wall", parent, new Vector3(0f, 1.5f, 12.5f), new Vector3(34f, 3f, 0.4f), wall);
            CreateBox("1F West Wall", parent, new Vector3(-17f, 1.5f, 0f), new Vector3(0.4f, 3f, 25f), wall);
            CreateBox("1F East Wall", parent, new Vector3(17f, 1.5f, 0f), new Vector3(0.4f, 3f, 25f), wall);
            CreateBox("2F Back Wall", parent, new Vector3(0f, 5.5f, 12.5f), new Vector3(34f, 3f, 0.4f), wall);
            CreateBox("2F West Rail", parent, new Vector3(-17f, 4.6f, 2f), new Vector3(0.35f, 1.2f, 21f), wall);
            CreateBox("2F East Rail", parent, new Vector3(17f, 4.6f, 2f), new Vector3(0.35f, 1.2f, 21f), wall);

            CreateBox("Office Divider", parent, new Vector3(-8.5f, 5.1f, 9.5f), new Vector3(0.3f, 2.2f, 5.5f), new Color(0.55f, 0.68f, 0.74f));
            CreateBox("Backyard Divider", parent, new Vector3(8.5f, 5.1f, 9.5f), new Vector3(0.3f, 2.2f, 5.5f), new Color(0.52f, 0.53f, 0.55f));
            CreateBox("Restroom Wall", parent, new Vector3(-8f, 5.1f, -6.5f), new Vector3(7f, 2.2f, 0.3f), new Color(0.66f, 0.76f, 0.8f));

            float rampLength = Mathf.Sqrt(52f);
            GameObject ramp = CreateBox(
                "West Stair Ramp",
                parent,
                new Vector3(-14f, 2f, -9f),
                new Vector3(3f, 0.45f, rampLength),
                new Color(0.42f, 0.55f, 0.68f));
            ramp.transform.rotation = Quaternion.Euler(-33.7f, 0f, 0f);

            for (int i = 0; i < 5; i++)
            {
                GameObject stripe = CreateBox(
                    "Ramp Stripe " + i,
                    ramp.transform,
                    Vector3.zero,
                    new Vector3(2.7f, 0.04f, 0.12f),
                    new Color(0.9f, 0.9f, 0.75f));
                stripe.transform.localPosition = new Vector3(0f, 0.24f, -2.4f + i * 1.2f);
                stripe.transform.localRotation = Quaternion.identity;
            }

            CreateBox("East Stair Blocked", parent, new Vector3(14f, 4.7f, -6.5f), new Vector3(3.5f, 1.4f, 0.35f), new Color(0.72f, 0.14f, 0.1f));
            CreateLabel("立入禁止 / 東階段", parent, new Vector3(14f, 5.8f, -6.35f), Color.red, 0.28f);

            CreateLabel("1F 売場・正面出入口", parent, new Vector3(0f, 2.4f, -11.5f), Color.white, 0.36f);
            CreateLabel("2F 売場 / 事務室 / バックヤード", parent, new Vector3(0f, 7f, 11.8f), Color.white, 0.34f);
        }

        static void CreateShelves(Transform parent)
        {
            Color shelf = new Color(0.24f, 0.32f, 0.38f);
            Color goodsA = new Color(0.82f, 0.55f, 0.18f);
            Color goodsB = new Color(0.25f, 0.62f, 0.42f);
            for (int floor = 0; floor < 2; floor++)
            {
                float y = floor == 0 ? 0.65f : 4.65f;
                for (int row = 0; row < 3; row++)
                {
                    float z = -2f + row * 3.3f;
                    for (int side = -1; side <= 1; side += 2)
                    {
                        float x = side * 5.2f;
                        CreateBox("Shelf", parent, new Vector3(x, y, z), new Vector3(5.2f, 1.3f, 0.75f), shelf);
                        for (int item = 0; item < 4; item++)
                        {
                            CreateBox(
                                "Goods",
                                parent,
                                new Vector3(x - 1.8f + item * 1.2f, y + 0.75f, z),
                                new Vector3(0.55f, 0.32f, 0.48f),
                                item % 2 == 0 ? goodsA : goodsB,
                                false);
                        }
                    }
                }
            }

            for (int i = 0; i < 4; i++)
            {
                CreateBox("Register", parent, new Vector3(-6f + i * 4f, 0.55f, -9.5f), new Vector3(2.5f, 1.1f, 1f), new Color(0.18f, 0.48f, 0.65f));
            }
        }

        static void CreateStations(Transform parent, TrainingWorld world)
        {
            Color a = new Color(0.12f, 0.55f, 0.88f);
            Color b = new Color(0.9f, 0.24f, 0.12f);
            Color c = new Color(0.12f, 0.72f, 0.38f);
            Color common = new Color(0.95f, 0.72f, 0.12f);

            AddStation(world, parent, "AlarmPanel", "自火報受信機 2-B", new Vector3(-14f, 4.8f, 10f), a);
            AddStation(world, parent, "ZoneMap", "警戒区域図", new Vector3(-11.7f, 4.8f, 10f), a);
            AddStation(world, parent, "OfficeRadio", "事務室 無線", new Vector3(-9.4f, 4.8f, 10f), a);
            AddStation(world, parent, "Phone", "模擬119番電話", new Vector3(-14f, 4.8f, 6.7f), a);
            AddStation(world, parent, "PaSystem", "館内放送設備", new Vector3(-10.8f, 4.8f, 6.7f), a);
            AddStation(world, parent, "FireDepartment", "消防隊 到着地点", new Vector3(-13.5f, 0.75f, -14f), a);

            AddStation(world, parent, "Extinguisher", "消火器", new Vector3(5f, 4.8f, 8.5f), b);
            AddStation(world, parent, "WestStair", "西階段（安全）", new Vector3(-14f, 4.55f, -5.5f), common);

            AddStation(world, parent, "RouteBoard", "避難経路図", new Vector3(0f, 4.8f, 2.4f), c);
            AddStation(world, parent, "Elevator", "エレベーター", new Vector3(0f, 4.8f, -6.5f), c);
            AddStation(world, parent, "SalesFloor", "売場 誘導地点", new Vector3(5.5f, 4.45f, 0.5f), c);
            AddStation(world, parent, "Restroom", "2F トイレ", new Vector3(-10f, 4.8f, -6.8f), c);

            world.WestStairTop = new Vector3(-14f, 4.1f, -5.7f);
            world.WestStairBottom = new Vector3(-14f, 0.1f, -12.2f);
            world.WestAssembly = new Vector3(-16f, 0.1f, -15f);
            world.FrontExit = new Vector3(0f, 0.1f, -14f);
            world.EastStairTop = new Vector3(14f, 4.1f, -6f);
        }

        static void CreateFire(
            Transform parent,
            TrainingWorld world,
            ScenarioData scenario)
        {
            world.FireRoot = new GameObject("Fire_Backyard_2F").transform;
            world.FireRoot.SetParent(parent, false);
            world.FireRoot.position = scenario.FireOrigin;

            GameObject flame = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            flame.name = "Flame Visual";
            flame.transform.SetParent(world.FireRoot, false);
            flame.transform.localPosition = new Vector3(0f, 0.65f, 0f);
            flame.transform.localScale = new Vector3(0.8f, 1.4f, 0.8f);
            Object.Destroy(flame.GetComponent<Collider>());
            SetMaterial(flame, new Color(1f, 0.18f, 0.02f));
            world.FlameVisual = flame.transform;

            GameObject inner = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            inner.name = "Flame Core";
            inner.transform.SetParent(flame.transform, false);
            inner.transform.localPosition = new Vector3(0f, -0.15f, -0.05f);
            inner.transform.localScale = new Vector3(0.58f, 0.72f, 0.58f);
            Object.Destroy(inner.GetComponent<Collider>());
            SetMaterial(inner, new Color(1f, 0.72f, 0.05f));

            GameObject smoke = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            smoke.name = "Smoke Visual";
            smoke.transform.SetParent(world.FireRoot, false);
            smoke.transform.localPosition = new Vector3(0f, 2f, 0f);
            smoke.transform.localScale = new Vector3(1.2f, 1.6f, 1.2f);
            Object.Destroy(smoke.GetComponent<Collider>());
            SetMaterial(smoke, new Color(0.15f, 0.17f, 0.18f));
            world.SmokeVisual = smoke.transform;

            var fireStation = world.FireRoot.gameObject.AddComponent<TrainingStation>();
            fireStation.Initialize("Fire", "2Fバックヤード 火元", new Color(1f, 0.18f, 0.02f));
            world.Stations.Add("Fire", fireStation);
            string zoneName = scenario.fire != null && !string.IsNullOrEmpty(scenario.fire.zoneName)
                ? scenario.fire.zoneName
                : "2階バックヤード";
            CreateLabel("火元：" + zoneName, world.FireRoot, new Vector3(0f, 3.2f, 0f), new Color(1f, 0.45f, 0.15f), 0.28f);
        }

        static void CreateCustomerSpawns(TrainingWorld world)
        {
            world.CustomerSpawns1F.AddRange(new[]
            {
                new Vector3(-10f, 0.1f, 3f), new Vector3(-5f, 0.1f, -1f),
                new Vector3(0f, 0.1f, 4f), new Vector3(6f, 0.1f, -2f),
                new Vector3(10f, 0.1f, 5f), new Vector3(-2f, 0.1f, -7f),
                new Vector3(9f, 0.1f, -7f)
            });
            world.CustomerSpawns2F.AddRange(new[]
            {
                new Vector3(-5f, 4.1f, 3f), new Vector3(1f, 4.1f, -2f),
                new Vector3(6f, 4.1f, 4f), new Vector3(9f, 4.1f, -3f),
                new Vector3(-11f, 4.1f, -8f)
            });
        }

        static void AddStation(
            TrainingWorld world,
            Transform parent,
            string key,
            string label,
            Vector3 position,
            Color color)
        {
            GameObject stationObject = CreateBox(
                key,
                parent,
                position,
                key == "FireDepartment" ? new Vector3(2.8f, 1.5f, 1.2f) : new Vector3(1.1f, 1.4f, 0.8f),
                color);
            var station = stationObject.AddComponent<TrainingStation>();
            station.Initialize(key, label, color);
            world.Stations.Add(key, station);
            CreateLabel(label, stationObject.transform, new Vector3(0f, 1.15f, 0f), Color.white, 0.19f);
        }

        static GameObject CreateBox(
            string name,
            Transform parent,
            Vector3 position,
            Vector3 scale,
            Color color,
            bool collider = true)
        {
            GameObject result = GameObject.CreatePrimitive(PrimitiveType.Cube);
            result.name = name;
            result.transform.SetParent(parent, false);
            result.transform.position = position;
            result.transform.localScale = scale;
            SetMaterial(result, color);
            if (!collider)
            {
                Object.Destroy(result.GetComponent<Collider>());
            }

            return result;
        }

        static void SetMaterial(GameObject target, Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) shader = Shader.Find("Sprites/Default");
            var material = new Material(shader) { color = color };
            Renderer renderer = target.GetComponent<Renderer>();
            if (renderer != null) renderer.material = material;
        }

        static void CreateLabel(
            string text,
            Transform parent,
            Vector3 localPosition,
            Color color,
            float characterSize)
        {
            var labelObject = new GameObject("Label " + text);
            labelObject.transform.SetParent(parent, false);
            labelObject.transform.localPosition = localPosition;
            TextMesh textMesh = labelObject.AddComponent<TextMesh>();
            if (JapaneseFont != null)
            {
                textMesh.font = JapaneseFont;
                MeshRenderer meshRenderer = labelObject.GetComponent<MeshRenderer>();
                if (meshRenderer != null) meshRenderer.sharedMaterial = JapaneseFont.material;
            }
            textMesh.text = text;
            textMesh.anchor = TextAnchor.MiddleCenter;
            textMesh.alignment = TextAlignment.Center;
            textMesh.characterSize = characterSize;
            textMesh.fontSize = 48;
            textMesh.color = color;
            labelObject.AddComponent<BillboardLabel>();
        }
    }
}
