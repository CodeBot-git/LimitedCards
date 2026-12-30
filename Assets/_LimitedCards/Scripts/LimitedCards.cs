using BepInEx;
using BepInEx.Configuration;
using DrawNCards;
using HarmonyLib;
using ModdingUtils.Utils;
using Photon.Pun;
using Sonigon;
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
    private static GameObject replacementCard;
    void Awake()
    {
        maxCardsConfig = Config.Bind(ModID, "MaxCards", 7, "The maximum amount of cards a player can have before they must get rid of cards (min. 2)");

        new Harmony("codebot.rounds.limitedcards").PatchAll();
    }

    void Start()
    {
        maxCards = Math.Max(maxCardsConfig.Value,2);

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
    private static void RPCA_DoEndDiscard(int[] cardIds, int targetCardId, int theInt = 0, int pickId = -1)
    {
        GameObject discardedCard = PhotonNetwork.GetPhotonView(targetCardId).gameObject;
        CardChoice.instance.SetFieldValue("spawnedCards", CardChoice.instance.InvokeMethod("CardFromIDs", [cardIds]));
        CardChoice.instance.StartCoroutine(IDoEndDiscard(CardChoice.instance,discardedCard,theInt,pickId));
    }
    private static IEnumerator IDoEndDiscard(CardChoice instance, GameObject discardedCard = null, int discardedId = 0, int pickId = -1)
    {
        List<GameObject> spawnedCards = (List<GameObject>)instance.GetFieldValue("spawnedCards");
        Vector3 endPos = CardChoiceVisuals.instance.transform.position;
        spawnedCards[discardedId].AddComponent<Rigidbody>().AddForce((spawnedCards[discardedId].transform.position - endPos) * UnityEngine.Random.Range(25f, 50f));
        spawnedCards[discardedId].GetComponent<Rigidbody>().AddTorque(UnityEngine.Random.onUnitSphere * UnityEngine.Random.Range(0f, 200f));
        spawnedCards[discardedId].AddComponent<RemoveAfterSeconds>().seconds = UnityEngine.Random.Range(0.25f, 0.5f);
        spawnedCards[discardedId].GetComponent<RemoveAfterSeconds>().shrink = true;

        yield return new WaitForSeconds(0.25f);

        Vector3 replaceStartPosition = replacementCard.transform.position;
        Vector3 replaceEndPosition = instance.transform.GetChild(discardedId).position;
        Quaternion replaceEndRotation = instance.transform.GetChild(discardedId).rotation;
        Vector3 replaceStartScale = replacementCard.transform.localScale;
        Vector3 replaceEndScale = instance.transform.GetChild(discardedId).localScale;

        float speed = (float)instance.GetFieldValue("speed");
        var curve = AnimationCurve.EaseInOut(0f,0f,1f,1f);

        float c = 0f;
        while (c < 1f)
        {
            CardChoiceVisuals.instance.framesToSnap = 1;
            Vector3 position = Vector3.LerpUnclamped(replaceStartPosition, replaceEndPosition, curve.Evaluate(c));
            Quaternion rotation = Quaternion.LerpUnclamped(Quaternion.identity, replaceEndRotation, curve.Evaluate(c));
            Vector3 scale = Vector3.LerpUnclamped(replaceStartScale, replaceEndScale, curve.Evaluate(c));
            replacementCard.transform.position = position;
            replacementCard.transform.rotation = rotation;
            replacementCard.transform.localScale = scale;
            instance.transform.GetChild(discardedId).position = position;
            instance.transform.GetChild(discardedId).rotation = rotation;
            instance.transform.GetChild(discardedId).localScale = scale;
            c += Time.deltaTime * speed * 2;
            yield return null;
        }

        replacementCard.transform.position = replaceEndPosition;
        replacementCard.transform.rotation = replaceEndRotation;
        replacementCard.transform.localScale = replaceEndScale;
        instance.transform.GetChild(discardedId).position = replaceEndPosition;
        instance.transform.GetChild(discardedId).rotation = replaceEndRotation;
        instance.transform.GetChild(discardedId).localScale = replaceEndScale;

        spawnedCards[discardedId] = replacementCard;

        List<Vector3> startPositions = new List<Vector3>();
        foreach (GameObject card in spawnedCards)
        {
            startPositions.Add(card.transform.position);
        }

        if (((Player)PlayerManager.instance.InvokeMethod("GetPlayerWithID", pickId)).data.view.IsMine)
        {
            replacementCard.GetComponentInChildren<ApplyCardStats>().Pick(pickId, false, (PickerType)instance.GetFieldValue("pickerType"));
        }

        curve = (AnimationCurve)instance.GetFieldValue("curve");
        c = 0f;
        while (c < 1f)
        {
            CardChoiceVisuals.instance.framesToSnap = 1;
            for (int i = 0; i < spawnedCards.Count; i++)
            {
                Vector3 position = Vector3.LerpUnclamped(startPositions[i], endPos, curve.Evaluate(c));
                spawnedCards[i].transform.position = position;
                c += Time.deltaTime * speed;
                yield return null;
            }
        }
        for (int i = 0; i < spawnedCards.Count; i++)
        {
            if ((bool)spawnedCards[i])
            {
                spawnedCards[i].GetComponentInChildren<CardVisuals>().Leave();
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

            List<Vector3> positions = ((List<Vector3>)m_GetPositions.Invoke(null, [numCards,0,true])).WorldPoint();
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
                if (positions[i].x >= 0f)
                {
                    Vector3 newHandPos = newChild.transform.GetChild(0).localPosition;
                    newHandPos.x *= -1;
                    newChild.transform.GetChild(0).localPosition = newHandPos;
                }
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
            if (isDiscarding)
            {
                return (CardChoiceVisuals.instance.transform.position.ScreenPoint() + Vector3.up * 0.2f).WorldPoint();
            }
            return CardChoiceVisuals.instance.transform.position;
        }
        static void RemoveCard(GameObject card)
        {
            if (!isDiscarding)
            {
                card.GetComponentInChildren<CardVisuals>().Leave();
            }
        }
        static void SetTransformForward(CardChoice instance, GameObject card, int theInt, float c, AnimationCurve curve)
        {
            if (c == 0f)
            {
                card.transform.SetZPosition(5f);
                originalRotation = card.transform.rotation;
                replacementCard = card;
            }
            if (isDiscarding)
            {
                Quaternion rotation = Quaternion.LerpUnclamped(originalRotation, Quaternion.identity, curve.Evaluate(c));
                if (c == 1f)
                {
                    rotation = Quaternion.identity;
                }
                card.transform.rotation = rotation;
                instance.transform.GetChild(theInt).rotation = rotation;
            }
        }
        static void SetTransformBack(CardChoice instance, int theInt, float c, AnimationCurve curve)
        {
            if (isDiscarding)
            {
                Quaternion rotation = Quaternion.LerpUnclamped(Quaternion.identity, originalRotation, curve.Evaluate(c));
                if (c == 1f)
                {
                    rotation = Quaternion.identity;
                }
                instance.transform.GetChild(theInt).rotation = rotation;
            }
        }
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            // this is really messy, but if i made a custom function to end a draw before a discard, it may break mods that also use a transpiler on IDoPickEnd

            List<CodeInstruction> codes = instructions.ToList();

            var type = original.DeclaringType;

            var m_replaceCards = AccessTools.Method(typeof(CardChoice), "ReplaceCards");
            var f_cardChoiceInstance = AccessTools.Field(typeof(CardChoiceVisuals), "instance");
            var m_cardVisualLeave = AccessTools.Method(typeof(CardVisuals), "Leave");
            var m_setPosition = AccessTools.Method(typeof(Transform), "set_position");
            var m_getInstance = AccessTools.Method(typeof(SoundPlayerStatic), "get_Instance");
            var m_playPlayerBallDisappear = AccessTools.Method(typeof(SoundPlayerStatic), "PlayPlayerBallDisappear");
            var f_endPos = AccessTools.GetDeclaredFields(type).First(f => f.Name.StartsWith("<endPos>"));

            int replaceCardsx = -1;
            int endPosx = -1;
            int removeCardx = -1;
            int rotateCardForwardx = -1;
            int moveCardForwardEndx = -1;
            int rotateCardBackx = -1;
            int moveCardBackEndx = -1;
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

            var m_setRotationForward = AccessTools.Method(typeof(CardChoiceEndPickPatch), "SetTransformForward");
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

            for (int i = 0; i < codes.Count - 4; i++)
            {
                if (codes[i + 2].opcode == OpCodes.Ldarg_0 && codes[i + 3].LoadsField(f_endPos) && codes[i + 4].Calls(AccessTools.Method(typeof(Vector3),"op_Subtraction")))
                {
                    moveCardForwardEndx = i;
                    break;
                }
            }
            if (moveCardForwardEndx == -1)
            {
                throw new Exception("[CardChoice PATCH] MOVE CARD FORWARD END INSERTION POSITION NOT FOUND");
            }

            codes.Insert(moveCardForwardEndx, new CodeInstruction(OpCodes.Ldloc_1));
            codes.Insert(moveCardForwardEndx + 1, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(moveCardForwardEndx + 2, new CodeInstruction(OpCodes.Ldfld, f_pickedCard));
            codes.Insert(moveCardForwardEndx + 3, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(moveCardForwardEndx + 4, new CodeInstruction(OpCodes.Ldfld, f_theInt));
            codes.Insert(moveCardForwardEndx + 5, new CodeInstruction(OpCodes.Ldc_R4, 1f));
            codes.Insert(moveCardForwardEndx + 6, new CodeInstruction(OpCodes.Ldloc_1));
            codes.Insert(moveCardForwardEndx + 7, new CodeInstruction(OpCodes.Ldfld, f_curve));
            codes.Insert(moveCardForwardEndx + 8, new CodeInstruction(OpCodes.Call, m_setRotationForward));
            codes.Insert(moveCardForwardEndx + 9, new CodeInstruction(OpCodes.Ldloc_1));
            codes.Insert(moveCardForwardEndx + 10, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MonoBehaviour), "get_transform")));
            codes.Insert(moveCardForwardEndx + 11, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(moveCardForwardEndx + 12, new CodeInstruction(OpCodes.Ldfld, f_theInt));
            codes.Insert(moveCardForwardEndx + 13, new CodeInstruction(OpCodes.Callvirt, AccessTools.Method(typeof(Transform), "GetChild")));
            codes.Insert(moveCardForwardEndx + 14, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(moveCardForwardEndx + 15, new CodeInstruction(OpCodes.Ldfld, f_endPos));
            codes.Insert(moveCardForwardEndx + 16, new CodeInstruction(OpCodes.Callvirt, m_setPosition));
            codes.Insert(moveCardForwardEndx + 17, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(moveCardForwardEndx + 18, new CodeInstruction(OpCodes.Ldfld, f_pickedCard));
            codes.Insert(moveCardForwardEndx + 19, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(GameObject), "get_transform")));
            codes.Insert(moveCardForwardEndx + 20, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(moveCardForwardEndx + 21, new CodeInstruction(OpCodes.Ldfld, f_endPos));
            codes.Insert(moveCardForwardEndx + 22, new CodeInstruction(OpCodes.Callvirt, m_setPosition));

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

            var m_setRotationBack = AccessTools.Method(typeof(CardChoiceEndPickPatch), "SetTransformBack");
            var f_softCurve = AccessTools.GetDeclaredFields(type).First(f => f.Name.StartsWith("<softCurve>"));

            codes.Insert(rotateCardBackx, new CodeInstruction(OpCodes.Ldloc_1));
            codes.Insert(rotateCardBackx + 1, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(rotateCardBackx + 2, new CodeInstruction(OpCodes.Ldfld, f_theInt));
            codes.Insert(rotateCardBackx + 3, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(rotateCardBackx + 4, new CodeInstruction(OpCodes.Ldfld, f_c));
            codes.Insert(rotateCardBackx + 5, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(rotateCardBackx + 6, new CodeInstruction(OpCodes.Ldfld, f_softCurve));
            codes.Insert(rotateCardBackx + 7, new CodeInstruction(OpCodes.Call, m_setRotationBack));

            for (int i = 0; i < codes.Count - 1; i++)
            {
                if (codes[i].Calls(m_getInstance) && codes[i+1].Calls(m_playPlayerBallDisappear))
                {
                    moveCardBackEndx = i;
                    break;
                }
            }
            if (moveCardBackEndx == -1)
            {
                throw new Exception("[CardChoice PATCH] MOVE CARD BACK END INSERTION POSITION NOT FOUND");
            }

            var f_endPos2 = AccessTools.GetDeclaredFields(type).First(f => f.Name.StartsWith("<endPos2>"));

            codes.Insert(moveCardBackEndx, new CodeInstruction(OpCodes.Ldloc_1));
            codes.Insert(moveCardBackEndx + 1, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(moveCardBackEndx + 2, new CodeInstruction(OpCodes.Ldfld, f_theInt));
            codes.Insert(moveCardBackEndx + 3, new CodeInstruction(OpCodes.Ldc_R4,1f));
            codes.Insert(moveCardBackEndx + 4, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(moveCardBackEndx + 5, new CodeInstruction(OpCodes.Ldfld, f_softCurve));
            codes.Insert(moveCardBackEndx + 6, new CodeInstruction(OpCodes.Call, m_setRotationBack));
            codes.Insert(moveCardBackEndx + 7, new CodeInstruction(OpCodes.Ldloc_1));
            codes.Insert(moveCardBackEndx + 8, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MonoBehaviour),"get_transform")));
            codes.Insert(moveCardBackEndx + 9, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(moveCardBackEndx + 10, new CodeInstruction(OpCodes.Ldfld, f_theInt));
            codes.Insert(moveCardBackEndx + 11, new CodeInstruction(OpCodes.Callvirt, AccessTools.Method(typeof(Transform),"GetChild")));
            codes.Insert(moveCardBackEndx + 12, new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(moveCardBackEndx + 13, new CodeInstruction(OpCodes.Ldfld, f_endPos2));
            codes.Insert(moveCardBackEndx + 14, new CodeInstruction(OpCodes.Callvirt, m_setPosition));

            return codes.AsEnumerable();
        }
    }

    [UnboundRPC]
    private static void RPCA_SetDiscarding(bool set)
    {
        isDiscarding = set;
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
                    Cards.instance.RemoveCardFromPlayer((Player)PlayerManager.instance.InvokeMethod("GetPlayerWithID", __instance.pickrID), (int)__instance.GetFieldValue("currentlySelectedCard"));
                    NetworkingManager.RPC(typeof(LimitedCards), "RPCA_DoEndDiscard", __instance.InvokeMethod("CardIDs"), pickedCard.GetComponent<PhotonView>().ViewID, pickedCard.GetComponent<PublicInt>().theInt, __instance.pickrID);
                    return false;
                }
                if (((Player)PlayerManager.instance.InvokeMethod("GetPlayerWithID", __instance.pickrID)).data.currentCards.Count >= maxCards)
                {
                    NetworkingManager.RPC(typeof(LimitedCards), "RPCA_SetDiscarding", true);
                    __instance.GetComponent<PhotonView>().RPC("RPCA_DoEndPick", RpcTarget.All, __instance.InvokeMethod("CardIDs"), pickedCard.GetComponent<PhotonView>().ViewID, pickedCard.GetComponent<PublicInt>().theInt, __instance.pickrID);
                    return false;
                }
            }
            return true;
        }
    }
}