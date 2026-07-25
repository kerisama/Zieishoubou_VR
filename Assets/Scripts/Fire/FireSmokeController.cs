using System;
using UnityEngine;
using UnityEngine.AI;

[RequireComponent(typeof(FireExtinguishable))]
public class FireSmokeController : MonoBehaviour
{
    [Header("煙")]
    public GameObject smokePrefab;
    public float smokeRiseSpeed = 0.6f;
    public float maxSmokeHeight = 3f;

    [Header("横に広がる煙")]
    public GameObject groundFogPrefab;

    public float CurrentSmokeHeight { get; private set; }
    public bool HasSpreadHorizontally { get; private set; }

    FireExtinguishable extinguishable;
    Transform smokeInstance;
    Vector3 basePosition;

    void Awake()
    {
        extinguishable = GetComponent<FireExtinguishable>();
        basePosition = transform.position;

        if (smokePrefab != null)
        {
            GameObject smokeObj = Instantiate(smokePrefab, basePosition,
                Quaternion.LookRotation(Vector3.up, Vector3.forward), transform);
            smokeInstance = smokeObj.transform;
        }
    }

    void Update()
    {
        if (extinguishable == null || extinguishable.IsExtinguished ||
            HasSpreadHorizontally || smokeInstance == null)
        {
            return;
        }

        CurrentSmokeHeight = Mathf.Min(CurrentSmokeHeight + smokeRiseSpeed * Time.deltaTime, maxSmokeHeight);
        smokeInstance.position = basePosition + Vector3.up * CurrentSmokeHeight;

        if (TryGetCeilingHeight(out float ceilingHeight))
        {
            SpreadHorizontally(basePosition + Vector3.up * ceilingHeight);
        }
        else if (CurrentSmokeHeight >= maxSmokeHeight)
        {
            SpreadHorizontally(smokeInstance.position);
        }
    }

    bool TryGetCeilingHeight(out float height)
    {
        const float skinOffset = 0.05f;
        height = 0f;
        Vector3 origin = basePosition + Vector3.up * skinOffset;
        RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.up, CurrentSmokeHeight, ~0,
            QueryTriggerInteraction.Ignore);
        Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        foreach (RaycastHit hit in hits)
        {
            if (hit.collider.transform.IsChildOf(transform) ||
                hit.collider.GetComponent<NavMeshObstacle>() != null)
            {
                continue;
            }

            height = hit.distance + skinOffset;
            return true;
        }

        return false;
    }

    void SpreadHorizontally(Vector3 position)
    {
        HasSpreadHorizontally = true;

        if (groundFogPrefab != null)
        {
            Instantiate(groundFogPrefab, position, groundFogPrefab.transform.rotation, transform);
        }
    }
}
