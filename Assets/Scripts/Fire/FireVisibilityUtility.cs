using UnityEngine;

/// <summary>
/// Determines whether a fire can actually be seen from the player's camera.
/// A fire must be inside the camera viewport and not hidden by scene geometry.
/// </summary>
public static class FireVisibilityUtility
{
    const float DefaultAimViewportTolerance = 0.14f;
    const int VisibilityHitCapacity = 64;
    static readonly RaycastHit[] VisibilityHits = new RaycastHit[VisibilityHitCapacity];

    public static bool IsVisible(
        Camera camera,
        FireExtinguishable fire,
        Transform viewerRoot = null)
    {
        if (camera == null || fire == null || !fire.gameObject.activeInHierarchy)
        {
            return false;
        }

        FireSpreadController spread = fire.GetComponent<FireSpreadController>();
        return IsWorldPointVisibleInternal(
            camera,
            GetObservationPoint(fire, spread),
            fire.transform,
            viewerRoot,
            spread);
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
        for (int i = 0; i < 8; i++)
        {
            Vector3 observationPoint = GetAimObservationPoint(
                i,
                basePosition,
                height,
                sideOffset);
            Vector3 viewportPoint = camera.WorldToViewportPoint(observationPoint);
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

            if (IsWorldPointVisibleInternal(
                    camera,
                    observationPoint,
                    fire.transform,
                    viewerRoot,
                    spread))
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
        FireSpreadController targetSpread = targetRoot != null
            ? targetRoot.GetComponent<FireSpreadController>()
            : null;
        return IsWorldPointVisibleInternal(
            camera,
            targetPoint,
            targetRoot,
            viewerRoot,
            targetSpread);
    }

    static bool IsWorldPointVisibleInternal(
        Camera camera,
        Vector3 targetPoint,
        Transform targetRoot,
        Transform viewerRoot,
        FireSpreadController targetSpread)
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

        int hitCount = Physics.RaycastNonAlloc(
            origin,
            toTarget / distance,
            VisibilityHits,
            distance,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore);

        float nearestDistance = Mathf.Infinity;
        bool nearestIsTarget = false;
        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = VisibilityHits[i];
            Collider collider = hit.collider;
            if (collider == null)
            {
                continue;
            }

            Transform hitTransform = collider.transform;
            if (IsTransformWithin(hitTransform, viewerRoot))
            {
                continue;
            }

            if (hit.distance >= nearestDistance)
            {
                continue;
            }

            nearestDistance = hit.distance;
            nearestIsTarget = IsTransformWithin(hitTransform, targetRoot) ||
                              (targetSpread != null &&
                               targetSpread.IsFireCollider(collider));
        }

        // Particle-only fires often have no collider. With no obstacle before the
        // observation point, the fire is visible.
        return float.IsInfinity(nearestDistance) || nearestIsTarget;
    }

    static Vector3 GetAimObservationPoint(
        int index,
        Vector3 basePosition,
        float height,
        Vector3 sideOffset)
    {
        switch (index)
        {
            case 0: return basePosition + Vector3.up * (height * 0.2f);
            case 1: return basePosition + Vector3.up * (height * 0.45f);
            case 2: return basePosition + Vector3.up * (height * 0.7f);
            case 3: return basePosition + Vector3.up * (height * 0.95f);
            case 4: return basePosition + Vector3.up * (height * 0.45f) - sideOffset;
            case 5: return basePosition + Vector3.up * (height * 0.45f) + sideOffset;
            case 6: return basePosition + Vector3.up * (height * 0.75f) - sideOffset;
            default: return basePosition + Vector3.up * (height * 0.75f) + sideOffset;
        }
    }

    static Vector3 GetObservationPoint(
        FireExtinguishable fire,
        FireSpreadController spread)
    {
        float height = 0.5f;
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

}
