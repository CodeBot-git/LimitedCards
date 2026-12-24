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
        static IEnumerator ReplaceCardsWrapper(CardChoice instance, GameObject pickedCard, bool clear)
        {
            UnityEngine.Debug.Log("checking if the player needs to discard...");
            UnityEngine.Debug.Log("pickrID before replacing cards: " + currentlyPicking);
            Player player = (Player)PlayerManager.instance.InvokeMethod("GetPlayerWithID", currentlyPicking);
            UnityEngine.Debug.Log("amount of cards: " + player.data.currentCards.Count);
            UnityEngine.Debug.Log("max cards: " + maxCards);
            if ((bool)player && player.data.currentCards.Count > maxCards)
            {
                UnityEngine.Debug.Log("starting discard");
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
            UnityEngine.Debug.Log("picks left in discard: " + instance.picks);
            instance.SetFieldValue("isPlaying", true);
            isDiscarding = true;

            yield return new WaitForSecondsRealtime(0.2f);
            var currentCards = ((Player)PlayerManager.instance.InvokeMethod("GetPlayerWithID", currentlyPicking)).data.currentCards;
            int numCards = currentCards.Count;
            List<Vector3> positions = DrawNCards.WorldToScreenExtensions.WorldPoint((List<Vector3>)m_GetPositions.Invoke(null, [numCards,0,true]));
            List<Quaternion> rotations = (List<Quaternion>)m_GetRotations.Invoke(null, [numCards]);
            Vector3 scale = (Vector3)m_GetScale.Invoke(null, [numCards]);
                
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
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> codes = instructions.ToList();

            var m_replaceCards = AccessTools.Method(typeof(CardChoice), "ReplaceCards");

            int replaceCardsx = -1;
            for (int i=2; i < instructions.Count() - 1; i++)
            {
                //UnityEngine.Debug.Log(i.ToString() + ": opcode - " + codes[i].opcode.ToString() + (codes[i].operand != null?(", operand - " + codes[i].operand.ToString()):""));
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
            if ((bool)pickedCard && isDiscarding)
            {
                UnityEngine.Debug.Log("pickrID before ending discard: " + __instance.pickrID);
                Cards.instance.RemoveCardFromPlayer((Player)PlayerManager.instance.InvokeMethod("GetPlayerWithID", __instance.pickrID), (int)__instance.GetFieldValue("currentlySelectedCard"));
                NetworkingManager.RPC(typeof(LimitedCards), "RPCA_DoEndDiscard", __instance, __instance.InvokeMethod("CardIDs"), pickedCard.GetComponent<PhotonView>().ViewID, pickedCard.GetComponent<PublicInt>().theInt, __instance.pickrID);
                return false;
            }
            return true;
        }
    }
}
