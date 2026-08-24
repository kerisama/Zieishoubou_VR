using System;
using System.IO;
using UnityEngine;

namespace VRTraining.MVP
{
    [Serializable]
    public sealed class ScenarioData
    {
        public string scenarioId = "S-01";
        public string name = "バックヤード出火";
        public string mapId = "Supermarket2F_Prototype";
        public int randomSeed = 20260816;
        public float timeLimitSeconds = 600f;
        public FireScenarioData fire = new FireScenarioData();
        public ExitScenarioData[] exits = Array.Empty<ExitScenarioData>();
        public CustomerScenarioData customers = new CustomerScenarioData();
        public EmployeeScenarioData[] employees = Array.Empty<EmployeeScenarioData>();

        public Vector3 FireOrigin
        {
            get
            {
                if (fire == null || fire.origin == null || fire.origin.Length != 3)
                {
                    return new Vector3(12f, 4.05f, 9.5f);
                }

                return new Vector3(fire.origin[0], fire.origin[1], fire.origin[2]);
            }
        }

        public void Validate()
        {
            if (string.IsNullOrWhiteSpace(scenarioId))
            {
                throw new InvalidDataException("scenarioId is required.");
            }

            if (randomSeed == 0)
            {
                throw new InvalidDataException("randomSeed must be non-zero for deterministic sessions.");
            }

            if (timeLimitSeconds <= 0f)
            {
                throw new InvalidDataException("timeLimitSeconds must be greater than zero.");
            }

            if (fire == null || fire.origin == null || fire.origin.Length != 3)
            {
                throw new InvalidDataException("fire.origin must contain exactly three coordinates.");
            }

            if (fire.initialArea <= 0f)
            {
                throw new InvalidDataException("fire.initialArea must be greater than zero.");
            }

            if (customers == null || customers.total < 8 || customers.total > 16)
            {
                throw new InvalidDataException("customers.total must be between 8 and 16 for the MVP.");
            }

            if (customers.knowledge == null ||
                customers.knowledge.all + customers.knowledge.partial + customers.knowledge.none != customers.total)
            {
                throw new InvalidDataException("Customer knowledge counts must equal customers.total.");
            }

            if (customers.normalcyBias == null ||
                customers.normalcyBias.high + customers.normalcyBias.mid + customers.normalcyBias.low != customers.total)
            {
                throw new InvalidDataException("Customer normalcy-bias counts must equal customers.total.");
            }

            if (customers.stragglers == null || customers.stragglers.Length != 1)
            {
                throw new InvalidDataException("S-01 must define exactly one straggler.");
            }
        }

        public static ScenarioData CreateDefault()
        {
            return new ScenarioData
            {
                scenarioId = "S-01",
                name = "バックヤード出火",
                mapId = "Supermarket2F_Prototype",
                randomSeed = 20260816,
                timeLimitSeconds = 600f,
                fire = new FireScenarioData
                {
                    origin = new[] { 12f, 4.05f, 9.5f },
                    floor = 2,
                    zoneCode = "2-B",
                    zoneName = "2階バックヤード",
                    burningObject = "段ボール",
                    initialArea = 0.6f,
                    spreadModifier = 1f,
                    forceExtinguishFailure = true
                },
                exits = new[]
                {
                    new ExitScenarioData { id = "stair_west", name = "西階段", type = "Stairway", safe = true },
                    new ExitScenarioData { id = "stair_east", name = "東階段", type = "Stairway", safe = false },
                    new ExitScenarioData { id = "exit_front", name = "正面出入口", type = "Main", safe = true },
                    new ExitScenarioData { id = "elevator_1", name = "エレベーター", type = "Elevator", prohibited = true }
                },
                customers = CustomerScenarioData.CreateDefault()
            };
        }
    }

    [Serializable]
    public sealed class FireScenarioData
    {
        public float[] origin = { 12f, 4.05f, 9.5f };
        public int floor = 2;
        public string zoneCode = "2-B";
        public string zoneName = "2階バックヤード";
        public string burningObject = "段ボール";
        public float initialArea = 0.6f;
        public float spreadModifier = 1f;
        public bool forceExtinguishFailure = true;
    }

    [Serializable]
    public sealed class ExitScenarioData
    {
        public string id;
        public string name;
        public string type;
        public bool safe;
        public bool prohibited;
    }

    [Serializable]
    public sealed class CustomerScenarioData
    {
        public int total = 12;
        public KnowledgeCounts knowledge = new KnowledgeCounts();
        public BiasCounts normalcyBias = new BiasCounts();
        public StragglerScenarioData[] stragglers =
        {
            new StragglerScenarioData
            {
                spawn = "restroom_2f",
                knowledge = "none",
                normalcyBias = "high"
            }
        };

        public static CustomerScenarioData CreateDefault()
        {
            return new CustomerScenarioData
            {
                total = 12,
                knowledge = new KnowledgeCounts { all = 3, partial = 5, none = 4 },
                normalcyBias = new BiasCounts { high = 3, mid = 6, low = 3 },
                stragglers = new[]
                {
                    new StragglerScenarioData
                    {
                        spawn = "restroom_2f",
                        knowledge = "none",
                        normalcyBias = "high"
                    }
                }
            };
        }
    }

    [Serializable]
    public sealed class KnowledgeCounts
    {
        public int all = 3;
        public int partial = 5;
        public int none = 4;
    }

    [Serializable]
    public sealed class BiasCounts
    {
        public int high = 3;
        public int mid = 6;
        public int low = 3;
    }

    [Serializable]
    public sealed class StragglerScenarioData
    {
        public string spawn;
        public string knowledge;
        public string normalcyBias;
    }

    [Serializable]
    public sealed class EmployeeScenarioData
    {
        public string role;
        public string spawn;
        public bool playerControlled;
    }

    public static class ScenarioLoader
    {
        public const string S01FileName = "S-01.json";

        public static ScenarioData LoadS01OrDefault()
        {
            try
            {
                string path = Path.Combine(Application.streamingAssetsPath, "Scenarios", S01FileName);
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException("Scenario file was not found.", path);
                }

                return FromJson(File.ReadAllText(path));
            }
            catch (Exception exception)
            {
                Debug.LogError(
                    "S-01 scenario data could not be loaded. The validated built-in fallback will be used.\n" +
                    exception);
                ScenarioData fallback = ScenarioData.CreateDefault();
                fallback.Validate();
                return fallback;
            }
        }

        public static ScenarioData FromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidDataException("Scenario JSON is empty.");
            }

            ScenarioData scenario = JsonUtility.FromJson<ScenarioData>(json);
            if (scenario == null)
            {
                throw new InvalidDataException("Scenario JSON could not be deserialized.");
            }

            scenario.Validate();
            return scenario;
        }
    }
}
