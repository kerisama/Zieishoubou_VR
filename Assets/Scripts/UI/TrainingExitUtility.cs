using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Resolves only concrete Exit trigger objects. The Game scene also contains
/// an Exit-tagged hierarchy container whose pivot is inside the facility; it
/// must never be treated as a training completion point.
/// </summary>
public static class TrainingExitUtility
{
    public static void CollectExitTriggers(Scene scene, List<Transform> destination)
    {
        if (destination == null)
        {
            return;
        }

        destination.Clear();
        GameObject[] taggedExits = GameObject.FindGameObjectsWithTag("Exit");
        for (int i = 0; i < taggedExits.Length; i++)
        {
            GameObject candidate = taggedExits[i];
            if (IsConcreteExitTrigger(candidate, scene))
            {
                destination.Add(candidate.transform);
            }
        }
    }

    public static bool IsConcreteExitTrigger(GameObject candidate, Scene scene)
    {
        if (candidate == null || candidate.scene != scene ||
            !candidate.activeInHierarchy)
        {
            return false;
        }

        Collider[] ownColliders = candidate.GetComponents<Collider>();
        for (int i = 0; i < ownColliders.Length; i++)
        {
            Collider collider = ownColliders[i];
            if (collider != null && collider.enabled && collider.isTrigger)
            {
                return true;
            }
        }

        return false;
    }

    public static GameObject FindFirstExitTrigger(Scene scene)
    {
        GameObject[] taggedExits = GameObject.FindGameObjectsWithTag("Exit");
        for (int i = 0; i < taggedExits.Length; i++)
        {
            if (IsConcreteExitTrigger(taggedExits[i], scene))
            {
                return taggedExits[i];
            }
        }

        return null;
    }
}
