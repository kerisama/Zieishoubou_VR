using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace VRTraining.Fire.Tests
{
    public sealed class FireAndSmokeControllerTests
    {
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
