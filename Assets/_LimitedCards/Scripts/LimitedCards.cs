using BepInEx;
using BepInEx.Configuration;
using DrawNCards;
using HarmonyLib;
using ModdingUtils.Utils;
using Photon.Pun;
using SoundImplementation;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using UnboundLib;
using UnboundLib.Networking;
using UnityEngine;

[BepInDependency("com.willis.rounds.unbound")]
[BepInDependency("pykess.rounds.plugins.pickncards")]
[BepInDependency("pykess.rounds.plugins.moddingutils")]
[BepInPlugin("codebot.rounds.limitedcards", "LimitedCards", "0.0.0")]
[BepInProcess("Rounds.exe")]
public class LimitedCards : BaseUnityPlugin
{
    public static string ModID = "LimitedCards";
    public static ConfigEntry<int> maxCardsConfig;
    private static int maxCards;
    private static int currentlyPicking = -1;
    private static MethodInfo m_GetPositions = AccessTools.Method(typeof(DrawNCards.DrawNCards), "GetPositions");
    private static MethodInfo m_GetRotations = AccessTools.Method(typeof(DrawNCards.DrawNCards), "GetRotations");
    private static MethodInfo m_GetScale = AccessTools.Method(typeof(DrawNCards.DrawNCards), "GetScale");
    private static bool isDiscarding = false;
    void Awake()
    {
        maxCardsConfig = Config.Bind(ModID, "MaxCards", 3, "The maximum amount of cards a player can have before they must get rid of cards");

        new Harmony("codebot.rounds.limitedcards").PatchAll();
    }

    void Start()
    {
        maxCards = maxCardsConfig.Value;

        Unbound.RegisterHandshake(ModID, OnHandshakeCompleted);
    }
    private void OnHandshakeCompleted()
    {
        if (PhotonNetwork.IsMasterClient)
        {
            NetworkingManager.RPC_Others(typeof(LimitedCards), nameof(SyncConfig), new object[] { maxCards });
        }
    }
    [UnboundRPC]
    public void SyncConfig(int host_max_cards)
    {
        maxCards = host_max_cards;
    }

    [UnboundRPC]
    private static void RPCA_DoEndDiscard(CardChoice instance, int[] cardIds, int targetCardId, int theInt = 0, int pickId = -1)
    {
        GameObject discardedCard = PhotonNetwork.GetPhotonView(targetCardId).gameObject;
        instance.SetFieldValue("spawnedCards", instance.InvokeMethod("CardFromIDs", [cardIds]));
        instance.StartCoroutine(IDoEndDiscard(instance,discardedCard,targetCardId,pickId));
    }
    private static IEnumerator IDoEndDiscard(CardChoice instance, GameObject discardedCard = null, int discardedId = 0, int pickId = -1)
    {
        List<GameObject> spawnedCards = (List<GameObject>)instance.GetFieldValue("spawnedCards");
        List<Vector3> startPositions = new List<Vector3>();
        foreach (GameObject card in spawnedCards)
        {
            startPositions.Add(card.transform.position);
        }
        Vector3 endPos = CardChoiceVisuals.instance.transform.position;
        var curve = (AnimationCurve)instance.GetFieldValue("curve");
        float speed = (float)instance.GetFieldValue("speed");
        float c = 0f;
        while (c < 1f)
        {
            CardChoiceVisuals.instance.framesToSnap = 1;
            for (int i=0; i<spawnedCards.Count; i++)
            {
                if (spawnedCards[i] != discardedCard)
                {
                    Vector3 position = Vector3.LerpUnclamped(startPositions[i], endPos, curve.Evaluate(c));
                    spawnedCards[i].transform.position = position;
                    c += Time.deltaTime * speed;
                    yield return null;
                }
            }
        }
        for (int i = 0; i < spawnedCards.Count; i++)
        {
            if ((bool)spawnedCards[i])
            {
                if (spawnedCards[i].gameObject == discardedCard)
                {
                    spawnedCards[i].AddComponent<Rigidbody>().AddForce((spawnedCards[i].transform.position - endPos) * UnityEngine.Random.Range(0f, 50f));
                    spawnedCards[i].GetComponent<Rigidbody>().AddTorque(UnityEngine.Random.onUnitSphere * UnityEngine.Random.Range(0f, 200f));
                    spawnedCards[i].AddComponent<RemoveAfterSeconds>().seconds = UnityEngine.Random.Range(0.5f, 1f);
                    spawnedCards[i].GetComponent<RemoveAfterSeconds>().shrink = true;
                }
                else
                {
                    spawnedCards[i].GetComponentInChildren<CardVisuals>().Leave();
                }
            }
        }
        SoundPlayerStatic.Instance.PlayPlayerBallDisappear();
        spawnedCards.Clear();
        isDiscarding = false;
        currentlyPicking = -1;
        if (((Player)PlayerManager.instance.InvokeMethod("GetPlayerWithID",pickId)).data.view.IsMine)
        {
            instance.StartCoroutine((IEnumerator)instance.InvokeMethod("ReplaceCards", [discardedCard, false]));
        }
    }

    //add a discarding phase after drawing a card if the player has too many cards
    [HarmonyPatch(typeof(CardChoice),"IDoEndPick",MethodType.Enumerator)]
    class CardChoiceEndPickPatch
    {
        private static Quaternion originalRotation;
        static IEnumerator ReplaceCardsWrapper(CardChoice instance, GameObject pickedCard, bool clear)
        {
            UnityEngine.Debug.Log("isDiscarding in ReplaceCardsWrapper: " + isDiscarding);
            if (isDiscarding)
            {
                instance.pickrID = currentlyPicking;
                yield return ReplaceCardsToDiscard(instance, pickedCard);
            }
            else
            {
                instance.StartCoroutine((IEnumerator)instance.InvokeMethod("ReplaceCards", [pickedCard, false]));
            }
        }
        static IEnumerator ReplaceCardsToDiscard(CardChoice instance, GameObject pickedCard)
        {
            instance.SetFieldValue("isPlaying", true);

            yield return new WaitForSecondsRealtime(0.2f);
            var currentCards = ((Player)PlayerManager.instance.InvokeMethod("GetPlayerWithID", currentlyPicking)).data.currentCards;
            int numCards = currentCards.Count;

            foreach (Transform child in ((Transform[])instance.GetFieldValue("children")).Skip(1))
            {
                UnityEngine.GameObject.Destroy(child.gameObject);
            }

            List<Vector3> positions = DrawNCards.WorldToScreenExtensions.WorldPoint((List<Vector3>)m_GetPositions.Invoke(null, [numCards,0,true]));
            List<Quaternion> rotations = (List<Quaternion>)m_GetRotations.Invoke(null, [numCards]);
            Vector3 scale = (Vector3)m_GetScale.Invoke(null, [numCards]);

            List<Transform> children = new List<Transform>() { ((Transform[])instance.GetFieldValue("children"))[0] };
            Transform original = children[0];

            original.position = positions[0];
            original.rotation = rotations[0];
            original.localScale = scale;

            for (int i = 1; i < numCards; i++)
            {
                GameObject newChild = UnityEngine.GameObject.Instantiate(original.gameObject, positions[i], rotations[i], instance.transform);
                newChild.name = children.Count.ToString();
                children.Add(newChild.transform);
            }

            instance.SetFieldValue("children", children.ToArray());

            for (int i = 0; i < numCards; i++)
            {
                var f_spawnedCards = AccessTools.Field(typeof(CardChoice), "spawnedCards");
                List<GameObject> spawnedCards = (List<GameObject>)f_spawnedCards.GetValue(instance);

                var card = currentCards[i];

                GameObject newCard = (GameObject)instance.InvokeMethod("Spawn", [card.gameObject, positions[i], rotations[i]]);
                newCard.GetComponent<CardInfo>().sourceCard = card;
                newCard.GetComponentInChildren<DamagableEvent>().GetComponent<Collider2D>().enabled = false;
                spawnedCards.Add(newCard);
                spawnedCards[i].AddComponent<PublicInt>().theInt = i;

                yield return new WaitForSecondsRealtime(0.1f);
            }
            instance.SetFieldValue("isPlaying", false);
        }
        static Vector3 GetEndPos()
        {
            UnityEngine.Debug.Log("isDiscarding in GetEndPos: " + isDiscarding);
            if (isDiscarding)
            {
                return WorldToScreenExtensions.WorldPoint(WorldToScreenExtensions.ScreenPoint(CardChoiceVisuals.instance.transform.position) + Vector3.up * 0.5f);
            }
            return CardChoiceVisuals.instance.transform.position;
        }
        static void RemoveCard(GameObject card)
        {
            UnityEngine.Debug.Log("isDiscarding in RemoveCard: " + isDiscarding);
            if (!isDiscarding)
            {
                card.GetComponentInChildren<CardVisuals>().Leave();
            }
        }
        static void SetRotationForward(CardChoice instance, GameObject card, int theInt, float c, AnimationCurve curve)
        {
            UnityEngine.Debug.Log("isDiscarding in SetRotationForward: " + isDiscarding);
            if (c == 0f)
            {
                originalRotation = card.transform.rotation;
            }
            if (isDiscarding)
            {
                Quaternion rotation = Quaternion.LerpUnclamped(originalRotation, Quaternion.identity, curve.Evaluate(c));
                card.transform.rotation = rotation;
                instance.transform.GetChild(theInt).rotation = rotation;
            }
        }
        static void SetRotationBack(CardChoice instance, int theInt, float c, AnimationCurve curve)
        {
            UnityEngine.Debug.Log("isDiscarding in SetRotationBack: " + isDiscarding);
            if (isDiscarding)
            {
                Quaternion rotation = Quaternion.LerpUnclamped(Quaternion.identity, originalRotation, curve.Evaluate(c));
                instance.transform.GetChild(theInt).rotation = rotation;
            }
        }
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            List<CodeInstruction> codes = instructions.ToList();

            var m_replaceCards = AccessTools.Method(typeof(CardChoice), "ReplaceCards");
            var f_cardChoiceInstance = AccessTools.Field(typeof(CardChoiceVisuals), "instance");
            var m_cardVisualLeave = AccessTools.Method(typeof(CardVisuals), "Leave");
            var m_setPosition = AccessTools.Method(typeof(Transform), "set_position");

            int replaceCardsx = -1;
            int endPosx = -1;
            int removeCardx = -1;
            int rotateCardForwardx = -1;
            int rotateCardBackx = -1;
            for (int i=1; i < codes.Count; i++)
            {
                UnityEngine.Debug.Log(i.ToString() + ": opcode - " + codes[i].opcode.ToString() + (codes[i].operand != null?(", operand - " + codes[i].operand.ToString()):""));
                
                if (codes[i].Calls(m_replaceCards) && codes[i - 1].opcode == OpCodes.Ldc_I4_0) 
                {
                    replaceCardsx = i;
                    break;
                }
            }
            if (replaceCardsx == -1)
            {
                throw new Exception("[CardChoice PATCH] REPLACECARDS CALL NOT FOUND");
            }

            var m_replaceCardsWrapper = AccessTools.Method(typeof(CardChoiceEndPickPatch), "ReplaceCardsWrapper");
            codes[replaceCardsx].operand = m_replaceCardsWrapper;

            for (int i = 0; i < codes.Count - 3; i++)
            {
                if (codes[i].LoadsField(f_cardChoiceInstance) && codes[i + 3].opcode == OpCodes.Stfld)
                {
                    endPosx = i;
                    break;
                }
            }
            if (endPosx == -1)
            {
                throw new Exception("[CardChoice PATCH] ENDPOS SET NOT FOUND");
            }

            var m_getEndPos = AccessTools.Method(typeof(CardChoiceEndPickPatch), "GetEndPos");
            codes[endPosx] = new CodeInstruction(OpCodes.Call, m_getEndPos);
            codes.RemoveAt(endPosx + 2);
            codes.RemoveAt(endPosx + 1);

            for (int i = 0; i < codes.Count - 1; i++)
            {
                if (codes[i].opcode == OpCodes.Callvirt && codes[i + 1].Calls(m_cardVisualLeave))
                {
                    removeCardx = i;
                    break;
                }
            }
            if (removeCardx == -1)
            {
                throw new Exception("[CardChoice PATCH] REMOVE CARD NOT FOUND");
            }

            var m_removeCard = AccessTools.Method(typeof(CardChoiceEndPickPatch), "RemoveCard");
            codes[removeCardx].operand = m_removeCard;
            codes.RemoveAt(removeCardx + 1);

            for (int i = 1; i < codes.Count - 1; i++)
            {
                if (codes[i - 1].Calls(m_setPosition) && codes[i].opcode == OpCodes.Ldarg_0 && codes[i + 1].opcode == OpCodes.Ldarg_0)
                {
                    rotateCardForwardx = i;
                    break;
                }
            }
            if (rotateCardForwardx == -1)
            {
                throw new Exception("[CardChoice PATCH] ROTATE CARD INSERTION POSITION NOT FOUND");
            }

            var type = original.DeclaringType;

            var m_setRotationForward = AccessTools.Method(typeof(CardChoiceEndPickPatch), "SetRotationForward");
            var f_pickedCard = AccessTools.Field(type, "pickedCard");
            var f_theInt = AccessTools.Field(type, "theInt");
            var f_c = AccessTools.GetDeclaredFields(type).First(f => f.Name.StartsWith("<c>"));
            var f_curve = AccessTools.Field(typeof(CardChoice), "curve");
            codes.Insert(rotateCardForwardx, new CodeInstruction(OpCodes.Ldloc_1));
            codes.Insert(rotateCardForwardx + 1, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(rotateCardForwardx + 2, new CodeInstruction(OpCodes.Ldfld,f_pickedCard));
            codes.Insert(rotateCardForwardx + 3, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(rotateCardForwardx + 4, new CodeInstruction(OpCodes.Ldfld, f_theInt));
            codes.Insert(rotateCardForwardx + 5, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(rotateCardForwardx + 6, new CodeInstruction(OpCodes.Ldfld, f_c));
            codes.Insert(rotateCardForwardx + 7, new CodeInstruction(OpCodes.Ldloc_1));
            codes.Insert(rotateCardForwardx + 8, new CodeInstruction(OpCodes.Ldfld, f_curve));
            codes.Insert(rotateCardForwardx + 9, new CodeInstruction(OpCodes.Call, m_setRotationForward));

            for (int i = 8; i < codes.Count - 1; i++)
            {
                if (codes[i - 1].Calls(m_setPosition) && codes[i].opcode == OpCodes.Ldarg_0 && codes[i + 1].opcode == OpCodes.Ldarg_0 && codes[i - 8].opcode == OpCodes.Stloc_S)
                {
                    rotateCardBackx = i;
                    break;
                }
            }
            if (rotateCardBackx == -1)
            {
                throw new Exception("[CardChoice PATCH] ROTATE CARD BACK INSERTION POSITION NOT FOUND");
            }

            var m_setRotationBack = AccessTools.Method(typeof(CardChoiceEndPickPatch), "SetRotationBack");
            var f_softCurve = AccessTools.GetDeclaredFields(type).First(f => f.Name.StartsWith("<softCurve>"));

            codes.Insert(rotateCardBackx, new CodeInstruction(OpCodes.Ldloc_1));
            codes.Insert(rotateCardBackx + 1, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(rotateCardBackx + 2, new CodeInstruction(OpCodes.Ldfld, f_theInt));
            codes.Insert(rotateCardBackx + 3, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(rotateCardBackx + 4, new CodeInstruction(OpCodes.Ldfld, f_c));
            codes.Insert(rotateCardBackx + 5, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(rotateCardBackx + 6, new CodeInstruction(OpCodes.Ldfld, f_softCurve));
            codes.Insert(rotateCardBackx + 7, new CodeInstruction(OpCodes.Call, m_setRotationBack));

            return codes.AsEnumerable();
        }
    }

    //make selecting the card during discarding actually work
    [HarmonyPatch(typeof(CardChoice),"Pick")]
    class CardChoicePickPatch
    {
        static bool Prefix(CardChoice __instance, GameObject pickedCard)
        {
            currentlyPicking = __instance.pickrID;
            if ((bool)pickedCard)
            {
                if (isDiscarding)
                {
                    UnityEngine.Debug.Log("discarding card...");
                    Cards.instance.RemoveCardFromPlayer((Player)PlayerManager.instance.InvokeMethod("GetPlayerWithID", __instance.pickrID), (int)__instance.GetFieldValue("currentlySelectedCard"));
                    NetworkingManager.RPC(typeof(LimitedCards), "RPCA_DoEndDiscard", __instance, __instance.InvokeMethod("CardIDs"), pickedCard.GetComponent<PhotonView>().ViewID, pickedCard.GetComponent<PublicInt>().theInt, __instance.pickrID);
                    return false;
                }
                isDiscarding = ((Player)PlayerManager.instance.InvokeMethod("GetPlayerWithID", __instance.pickrID)).data.currentCards.Count >= maxCards;
                UnityEngine.Debug.Log("new isDiscarding value: " + isDiscarding);
            }
            return true;
        }
    }
}
