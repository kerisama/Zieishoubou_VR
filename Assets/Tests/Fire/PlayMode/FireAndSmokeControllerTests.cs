using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.TestTools;

namespace VRTraining.Fire.Tests
{
    public sealed class FireAndSmokeControllerTests
    {
        [Test]
        public void QuestEffectCatalog_KeepsLightweightEffectsInPlayerBuild()
        {
            QuestEffectCatalog catalog = QuestEffectCatalog.Load();

            Assert.That(catalog, Is.Not.Null);
            Assert.That(catalog.smokePrefab, Is.Not.Null);
            Assert.That(catalog.groundFogPrefab, Is.Not.Null);
            Assert.That(catalog.fireMaterial, Is.Not.Null);
            Assert.That(catalog.smokeMaterial, Is.Not.Null);
            Assert.That(catalog.groundFogMaterial, Is.Not.Null);
            Assert.That(catalog.fireMaterial.IsKeywordEnabled("_SOFTPARTICLES_ON"), Is.False);
            Assert.That(catalog.smokeMaterial.IsKeywordEnabled("_SOFTPARTICLES_ON"), Is.False);
            Assert.That(catalog.groundFogMaterial.IsKeywordEnabled("_SOFTPARTICLES_ON"), Is.False);
        }

        [UnityTest]
        public IEnumerator BurningAreaAtOneSquareMetre_BecomesUnextinguishable()
        {
            GameObject fireObject = CreateInactiveFire("Area Limit Fire");
            FireExtinguishable fire = fireObject.GetComponent<FireExtinguishable>();
            FireSpreadController spread = fireObject.AddComponent<FireSpreadController>();
            spread.initialRadius = 0.5f;
            spread.radiusGrowthPerStep = 0.1f;
            spread.initialHeight = 0.25f;
            spread.heightGrowthPerStep = 0f;
            spread.spreadInterval = 0.1f;
            spread.unextinguishableArea = 1f;
            spread.blockedMargin = 0f;

            fireObject.SetActive(true);
            Assert.That(spread.CurrentArea, Is.LessThan(1f));
            yield return new WaitForSeconds(0.15f);

            Assert.That(spread.CurrentArea, Is.GreaterThanOrEqualTo(1f));
            Assert.That(fire.IsUnextinguishable, Is.True);
            Assert.That(
                fire.UnextinguishableReasons &
                FireUnextinguishableReason.BurningAreaReachedLimit,
                Is.Not.EqualTo(FireUnextinguishableReason.None));

            Vector3 scaleBeforeSpray = fireObject.transform.localScale;
            fire.ReceiveExtinguisherSpray(10f);
            Assert.That(fire.IsExtinguished, Is.False);
            Assert.That(fireObject.transform.localScale, Is.EqualTo(scaleBeforeSpray));

            yield return DestroyTestObject(fireObject);
        }

        [UnityTest]
        public IEnumerator FlameTouchingOverheadObject_BecomesUnextinguishable()
        {
            GameObject ceiling = CreateCeiling(0.75f);
            GameObject fireObject = CreateInactiveFire("Ceiling Contact Fire");
            FireExtinguishable fire = fireObject.GetComponent<FireExtinguishable>();
            FireSpreadController spread = fireObject.AddComponent<FireSpreadController>();
            spread.initialRadius = 0.1f;
            spread.radiusGrowthPerStep = 0f;
            spread.initialHeight = 0.4f;
            spread.heightGrowthPerStep = 0.4f;
            spread.spreadInterval = 0.1f;
            spread.unextinguishableArea = 100f;
            spread.ceilingClearance = 0.05f;
            spread.blockedMargin = 0f;

            Physics.SyncTransforms();
            fireObject.SetActive(true);
            yield return new WaitForSeconds(0.15f);

            Assert.That(spread.HasReachedCeiling, Is.True);
            Assert.That(spread.DetectedCeilingHeight, Is.EqualTo(0.75f).Within(0.02f));
            Assert.That(spread.CurrentHeight, Is.EqualTo(0.7f).Within(0.02f));
            Assert.That(fire.IsUnextinguishable, Is.True);
            Assert.That(
                fire.UnextinguishableReasons &
                FireUnextinguishableReason.FlameReachedCeiling,
                Is.Not.EqualTo(FireUnextinguishableReason.None));

            fire.ReceiveExtinguisherSpray(10f);
            Assert.That(fire.IsExtinguished, Is.False);

            Object.Destroy(ceiling);
            yield return DestroyTestObject(fireObject);
        }

        [UnityTest]
        public IEnumerator SpreadDisabled_FireKeepsItsInitialSize()
        {
            GameObject fireObject = CreateInactiveFire("No Spread Fire");
            FireSpreadController spread = fireObject.AddComponent<FireSpreadController>();
            spread.initialRadius = 0.5f;
            spread.radiusGrowthPerStep = 1f;
            spread.initialHeight = 1f;
            spread.heightGrowthPerStep = 1f;
            spread.spreadInterval = 0.1f;
            spread.unextinguishableArea = 100f;
            spread.blockedMargin = 0f;
            spread.SpreadEnabled = false;

            fireObject.SetActive(true);
            float initialRadius = spread.CurrentRadius;
            float initialHeight = spread.CurrentHeight;
            yield return new WaitForSeconds(0.25f);

            Assert.That(spread.CurrentRadius, Is.EqualTo(initialRadius));
            Assert.That(spread.CurrentHeight, Is.EqualTo(initialHeight));
            Assert.That(fireObject.GetComponent<FireExtinguishable>().CanBeExtinguished, Is.True);

            yield return DestroyTestObject(fireObject);
        }

        [UnityTest]
        public IEnumerator SmokeStartsAtFireCentre_ThenDescendsInExactlyFourStages()
        {
            GameObject ceiling = CreateCeiling(1.5f);
            GameObject fireObject = CreateInactiveFire("Four Stage Smoke Fire");

            FireSpreadController spread = fireObject.AddComponent<FireSpreadController>();
            spread.initialRadius = 0.1f;
            spread.radiusGrowthPerStep = 0f;
            spread.initialHeight = 1f;
            spread.heightGrowthPerStep = 0f;
            spread.unextinguishableArea = 100f;
            spread.blockedMargin = 0f;
            spread.enabled = false;

            FireSmokeController smoke = fireObject.AddComponent<FireSmokeController>();
            smoke.smokeRiseSpeed = 20f;
            smoke.maxSmokeHeight = 5f;
            smoke.ceilingSkin = 0.05f;
            smoke.horizontalSpreadSpeed = 10f;
            smoke.maxHorizontalRadius = 2f;
            smoke.descentStageInterval = 0.05f;
            smoke.descentDistancePerStage = 0.25f;
            smoke.descentTransitionDuration = 0.05f;
            smoke.openingSampleSpacing = 10f;

            Physics.SyncTransforms();
            fireObject.SetActive(true);
            yield return new WaitForSeconds(0.3f);

            Assert.That(smoke.SmokeSourcePosition, Is.EqualTo(new Vector3(0f, 0.5f, 0f)));
            Assert.That(smoke.HasReachedCeiling, Is.True);
            Assert.That(smoke.HasSpreadHorizontally, Is.True);
            Assert.That(smoke.CurrentDescentStage, Is.EqualTo(FireSmokeController.DescentStageCount));
            Assert.That(FireSmokeController.DescentStageCount, Is.EqualTo(4));
            Assert.That(smoke.CurrentLowestSmokeY, Is.LessThan(1f));

            Object.Destroy(ceiling);
            yield return DestroyTestObject(fireObject);
        }

        [UnityTest]
        public IEnumerator FireHazardCollider_HasCircularCylinderFootprint()
        {
            GameObject fireObject = CreateInactiveFire("Cylinder Fire");
            FireSpreadController spread = fireObject.AddComponent<FireSpreadController>();
            spread.initialRadius = 0.5f;
            spread.initialHeight = 2f;
            spread.radiusGrowthPerStep = 0f;
            spread.heightGrowthPerStep = 0f;
            spread.blockedMargin = 0f;
            spread.unextinguishableArea = 100f;
            spread.enabled = false;

            fireObject.SetActive(true);
            Physics.SyncTransforms();
            yield return null;

            GameObject hazard = GameObject.Find("Cylinder Fire Hazard Volume");
            Assert.That(hazard, Is.Not.Null);
            Assert.That(hazard.GetComponent<BoxCollider>(), Is.Null);
            MeshCollider cylinder = hazard.GetComponent<MeshCollider>();
            Assert.That(cylinder, Is.Not.Null);

            Assert.That(
                Physics.Raycast(
                    new Vector3(0f, 3f, 0f),
                    Vector3.down,
                    out RaycastHit centreHit,
                    4f),
                Is.True);
            Assert.That(centreHit.collider, Is.SameAs(cylinder));

            // This point was inside the old square footprint but is outside a
            // radius-0.5 cylinder, so it must not collide with the fire.
            Assert.That(
                Physics.Raycast(
                    new Vector3(0.45f, 3f, 0.45f),
                    Vector3.down,
                    4f),
                Is.False);

            yield return DestroyTestObject(fireObject);
        }

        [UnityTest]
        public IEnumerator FireHazardCollider_IsNinetyPercentOfBlockedVolume()
        {
            GameObject fireObject = CreateInactiveFire("Scaled Fire");
            FireSpreadController spread = fireObject.AddComponent<FireSpreadController>();
            spread.initialRadius = 1f;
            spread.initialHeight = 2f;
            spread.radiusGrowthPerStep = 0f;
            spread.heightGrowthPerStep = 0f;
            spread.blockedMargin = 0f;
            spread.unextinguishableArea = 100f;
            spread.enabled = false;

            fireObject.SetActive(true);
            Physics.SyncTransforms();
            yield return null;

            // 半径 1m・高さ 2m の通行禁止範囲に対して、当たり判定は半径 0.9m・高さ 1.8m（底は床のまま）。
            Assert.That(spread.colliderScale, Is.EqualTo(0.9f));
            Assert.That(Physics.Raycast(new Vector3(0.85f, 3f, 0f), Vector3.down, 4f), Is.True);
            Assert.That(Physics.Raycast(new Vector3(0.95f, 3f, 0f), Vector3.down, 4f), Is.False);
            Assert.That(Physics.Raycast(new Vector3(-2f, 1.75f, 0f), Vector3.right, 4f), Is.True);
            Assert.That(Physics.Raycast(new Vector3(-2f, 1.85f, 0f), Vector3.right, 4f), Is.False);
            Assert.That(Physics.Raycast(new Vector3(-2f, 0.05f, 0f), Vector3.right, 4f), Is.True);

            yield return DestroyTestObject(fireObject);
        }

        [UnityTest]
        public IEnumerator FireNavMeshObstacle_MatchesBlockedRadiusAndFlameHeight()
        {
            GameObject fireObject = CreateInactiveFire("Obstacle Fire");
            FireSpreadController spread = fireObject.AddComponent<FireSpreadController>();
            spread.initialRadius = 0.5f;
            spread.initialHeight = 1.5f;
            spread.radiusGrowthPerStep = 0f;
            spread.heightGrowthPerStep = 0f;
            spread.blockedMargin = 2f;
            spread.unextinguishableArea = 100f;
            spread.enabled = false;

            fireObject.SetActive(true);
            yield return null;

            GameObject hazard = GameObject.Find("Obstacle Fire Hazard Volume");
            Assert.That(hazard, Is.Not.Null);
            NavMeshObstacle obstacle = hazard.GetComponent<NavMeshObstacle>();
            Assert.That(obstacle, Is.Not.Null);

            // NavMeshObstacle の大きさはローカル空間で測られるので、拡大をかけた実寸で比べる。
            // NPC が避ける範囲は半径 0.5m＋blockedMargin 2m、高さは炎の高さ。
            Vector3 scale = hazard.transform.lossyScale;
            Assert.That(obstacle.radius * Mathf.Max(scale.x, scale.z), Is.EqualTo(2.5f).Within(0.001f));
            Assert.That(obstacle.height * scale.y, Is.EqualTo(1.5f).Within(0.001f));
            Assert.That(obstacle.center, Is.EqualTo(Vector3.zero));

            yield return DestroyTestObject(fireObject);
        }

        [UnityTest]
        public IEnumerator FireInCameraView_WithNoObstacle_IsVisible()
        {
            Camera camera = CreateCamera();
            GameObject fireObject = CreateInactiveFire("Visible Fire");
            fireObject.transform.position = new Vector3(0f, 0f, 5f);
            fireObject.SetActive(true);
            Physics.SyncTransforms();
            yield return null;

            Assert.That(
                FireVisibilityUtility.IsVisible(
                    camera,
                    fireObject.GetComponent<FireExtinguishable>(),
                    camera.transform),
                Is.True);

            Object.Destroy(camera.gameObject);
            yield return DestroyTestObject(fireObject);
        }

        [UnityTest]
        public IEnumerator FireBehindCamera_IsNotVisible()
        {
            Camera camera = CreateCamera();
            GameObject fireObject = CreateInactiveFire("Fire Behind Camera");
            fireObject.transform.position = new Vector3(0f, 0f, -5f);
            fireObject.SetActive(true);
            Physics.SyncTransforms();
            yield return null;

            Assert.That(
                FireVisibilityUtility.IsVisible(
                    camera,
                    fireObject.GetComponent<FireExtinguishable>(),
                    camera.transform),
                Is.False);

            Object.Destroy(camera.gameObject);
            yield return DestroyTestObject(fireObject);
        }

        [UnityTest]
        public IEnumerator FireBehindWall_IsNotVisible()
        {
            Camera camera = CreateCamera();
            GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "Visibility Test Wall";
            wall.transform.position = new Vector3(0f, 0.5f, 2.5f);
            wall.transform.localScale = new Vector3(2f, 2f, 0.2f);

            GameObject fireObject = CreateInactiveFire("Occluded Fire");
            fireObject.transform.position = new Vector3(0f, 0f, 5f);
            fireObject.SetActive(true);
            Physics.SyncTransforms();
            yield return null;

            Assert.That(
                FireVisibilityUtility.IsVisible(
                    camera,
                    fireObject.GetComponent<FireExtinguishable>(),
                    camera.transform),
                Is.False);

            Object.Destroy(wall);
            Object.Destroy(camera.gameObject);
            yield return DestroyTestObject(fireObject);
        }

        [UnityTest]
        public IEnumerator FireNearViewCentre_IsAimedAt()
        {
            Camera camera = CreateCamera();
            GameObject fireObject = CreateInactiveFire("Centred Fire");
            fireObject.transform.position = new Vector3(0f, 0f, 5f);
            fireObject.SetActive(true);
            Physics.SyncTransforms();
            yield return null;

            Assert.That(
                FireVisibilityUtility.IsAimedAt(
                    camera,
                    fireObject.GetComponent<FireExtinguishable>(),
                    camera.transform),
                Is.True);

            Object.Destroy(camera.gameObject);
            yield return DestroyTestObject(fireObject);
        }

        [UnityTest]
        public IEnumerator VisibleFireAwayFromViewCentre_IsNotAimedAt()
        {
            Camera camera = CreateCamera();
            GameObject fireObject = CreateInactiveFire("Off-centre Fire");
            fireObject.transform.position = new Vector3(3f, 0f, 5f);
            fireObject.SetActive(true);
            Physics.SyncTransforms();
            yield return null;

            Assert.That(
                FireVisibilityUtility.IsVisible(
                    camera,
                    fireObject.GetComponent<FireExtinguishable>(),
                    camera.transform),
                Is.True);
            Assert.That(
                FireVisibilityUtility.IsAimedAt(
                    camera,
                    fireObject.GetComponent<FireExtinguishable>(),
                    camera.transform),
                Is.False);

            Object.Destroy(camera.gameObject);
            yield return DestroyTestObject(fireObject);
        }

        [UnityTest]
        public IEnumerator FireBehindWall_IsNotAimedAt()
        {
            Camera camera = CreateCamera();
            GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "Aim Test Wall";
            wall.transform.position = new Vector3(0f, 0.5f, 2.5f);
            wall.transform.localScale = new Vector3(2f, 2f, 0.2f);

            GameObject fireObject = CreateInactiveFire("Occluded Aimed Fire");
            fireObject.transform.position = new Vector3(0f, 0f, 5f);
            fireObject.SetActive(true);
            Physics.SyncTransforms();
            yield return null;

            Assert.That(
                FireVisibilityUtility.IsAimedAt(
                    camera,
                    fireObject.GetComponent<FireExtinguishable>(),
                    camera.transform),
                Is.False);

            Object.Destroy(wall);
            Object.Destroy(camera.gameObject);
            yield return DestroyTestObject(fireObject);
        }

        static Camera CreateCamera()
        {
            var cameraObject = new GameObject("Fire Visibility Test Camera");
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = 100f;
            camera.fieldOfView = 60f;
            return camera;
        }

        static GameObject CreateInactiveFire(string objectName)
        {
            var fireObject = new GameObject(objectName);
            fireObject.SetActive(false);
            fireObject.AddComponent<FireExtinguishable>();
            return fireObject;
        }

        static GameObject CreateCeiling(float undersideY)
        {
            GameObject ceiling = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ceiling.name = "Test Ceiling";
            ceiling.transform.position = new Vector3(0f, undersideY + 0.05f, 0f);
            ceiling.transform.localScale = new Vector3(4f, 0.1f, 4f);
            return ceiling;
        }

        static IEnumerator DestroyTestObject(GameObject fireObject)
        {
            string hazardName = fireObject.name + " Hazard Volume";
            Object.Destroy(fireObject);
            yield return null;

            GameObject hazard = GameObject.Find(hazardName);
            if (hazard != null)
            {
                Object.Destroy(hazard);
                yield return null;
            }
        }
    }
}
