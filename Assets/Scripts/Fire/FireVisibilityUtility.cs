using System;
using UnityEngine;

/// <summary>
/// Determines whether a fire can actually be seen from the player's camera.
/// A fire must be inside the camera viewport and not hidden by scene geometry.
/// </summary>
public static class FireVisibilityUtility
{
    const float DefaultAimViewportTolerance = 0.14f;

    public static bool IsVisible(
        Camera camera,
        FireExtinguishable fire,
        Transform viewerRoot = null)
    {
        if (camera == null || fire == null || !fire.gameObject.activeInHierarchy)
        {
            return false;
        }

        return IsWorldPointVisible(
            camera,
            GetObservationPoint(fire),
            fire.transform,
            viewerRoot);
    }

    /// <summary>
    /// Returns true when a visible part of the fire is close to the centre of
    /// the player's view. Several points are sampled because the fire pivot or
    /// its vertical centre can be hidden by furniture while the flame above it
    /// is still plainly visible.
    /// </summary>
    public static bool IsAimedAt(
        Camera camera,
        FireExtinguishable fire,
        Transform viewerRoot = null,
        float viewportTolerance = DefaultAimViewportTolerance)
    {
        if (camera == null || fire == null || !fire.gameObject.activeInHierarchy)
        {
            return false;
        }

        float height = 1f;
        float radius = 0.5f;
        FireSpreadController spread = fire.GetComponent<FireSpreadController>();
        if (spread != null)
        {
            height = Mathf.Max(0.25f, spread.CurrentHeight);
            radius = Mathf.Max(0.1f, spread.CurrentRadius);
        }

        float tolerance = Mathf.Clamp(viewportTolerance, 0.01f, 0.5f);
        Vector3 basePosition = fire.transform.position;
        Vector3 sideOffset = camera.transform.right * Mathf.Min(radius * 0.6f, 1f);
        Vector3[] observationPoints =
        {
            basePosition + Vector3.up * (height * 0.2f),
            basePosition + Vector3.up * (height * 0.45f),
            basePosition + Vector3.up * (height * 0.7f),
            basePosition + Vector3.up * (height * 0.95f),
            basePosition + Vector3.up * (height * 0.45f) - sideOffset,
            basePosition + Vector3.up * (height * 0.45f) + sideOffset,
            basePosition + Vector3.up * (height * 0.75f) - sideOffset,
            basePosition + Vector3.up * (height * 0.75f) + sideOffset
        };

        for (int i = 0; i < observationPoints.Length; i++)
        {
            Vector3 viewportPoint = camera.WorldToViewportPoint(observationPoints[i]);
            if (viewportPoint.z < camera.nearClipPlane ||
                viewportPoint.z > camera.farClipPlane)
            {
                continue;
            }

            float viewportDistance = Vector2.Distance(
                new Vector2(viewportPoint.x, viewportPoint.y),
                new Vector2(0.5f, 0.5f));
            if (viewportDistance > tolerance)
            {
                continue;
            }

            if (IsWorldPointVisible(
                    camera,
                    observationPoints[i],
                    fire.transform,
                    viewerRoot))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsWorldPointVisible(
        Camera camera,
        Vector3 targetPoint,
        Transform targetRoot,
        Transform viewerRoot = null)
    {
        if (camera == null)
        {
            return false;
        }

        Vector3 viewportPoint = camera.WorldToViewportPoint(targetPoint);
        if (viewportPoint.z < camera.nearClipPlane ||
            viewportPoint.z > camera.farClipPlane ||
            viewportPoint.x < 0f || viewportPoint.x > 1f ||
            viewportPoint.y < 0f || viewportPoint.y > 1f)
        {
            return false;
        }

        Vector3 origin = camera.transform.position;
        Vector3 toTarget = targetPoint - origin;
        float distance = toTarget.magnitude;
        if (distance <= 0.001f)
        {
            return true;
        }

        RaycastHit[] hits = Physics.RaycastAll(
            origin,
            toTarget / distance,
            distance,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore);
        Array.Sort(hits, CompareHitDistance);
        FireSpreadController targetSpread = targetRoot != null
            ? targetRoot.GetComponent<FireSpreadController>()
            : null;

        for (int i = 0; i < hits.Length; i++)
        {
            Collider collider = hits[i].collider;
            if (collider == null)
            {
                continue;
            }

            Transform hitTransform = collider.transform;
            if (IsTransformWithin(hitTransform, viewerRoot))
            {
                continue;
            }

            if (IsTransformWithin(hitTransform, targetRoot))
            {
                return true;
            }

            // FireSpreadController keeps its navigation/collision volume as a
            // separate root object so that extinguishing scale changes do not
            // distort it. It still represents the target fire, not an obstacle.
            if (targetSpread != null && targetSpread.IsFireCollider(collider))
            {
                return true;
            }

            return false;
        }

        // Particle-only fires often have no collider. With no obstacle before the
        // observation point, the fire is visible.
        return true;
    }

    static Vector3 GetObservationPoint(FireExtinguishable fire)
    {
        float height = 0.5f;
        FireSpreadController spread = fire.GetComponent<FireSpreadController>();
        if (spread != null)
        {
            height = Mathf.Max(0.25f, spread.CurrentHeight * 0.5f);
        }

        return fire.transform.position + Vector3.up * height;
    }

    static bool IsTransformWithin(Transform candidate, Transform root)
    {
        return root != null &&
               (candidate == root || candidate.IsChildOf(root));
    }

    static int CompareHitDistance(RaycastHit left, RaycastHit right)
    {
        return left.distance.CompareTo(right.distance);
    }
}
