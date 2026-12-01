using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite.Model;
using Eremite.Model.Effects.Payment;
using Eremite.Model.State;
using Eremite.Services;
using Eremite.View;
using Eremite.View.Popups.Recipes;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// B-35: the payments popup (PaymentsPopup: goods an effect asks for by a date, with a penalty if not paid; each slot's Pay button and its
/// automatic payment dropdown) and the game's yes-or-no question (DecisionPopup), answered with its own Confirm or Cancel.
/// </summary>
internal static class PaymentTools
{
    private static readonly Regex Tags = new("<[^>]*>", RegexOptions.Compiled);

    private static string Text(Func<string> text)
    {
        try
        {
            string value = text();
            return value == null || value.Contains("Missing key<") ? null : Regex.Replace(Tags.Replace(value, ""), @"\s+", " ").Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Settings Settings => Eremite.Controller.MainController.Instance.Settings;

    private static string GoodName(string good) => Text(() => Settings.GetGood(good).displayName.Text) ?? good;

    private static List<PaymentState> States(IGameServices game) => game.StateService.Effects.payments;

    internal static object Describe(IGameServices game, PaymentState s, int index)
    {
        PaymentEffectModel model = game.PaymentsService.GetModel(s);
        EffectModel penalty = Settings.GetEffect(s.penaltyModel);
        return new
        {
            payment = index,
            good = s.payment.name,
            displayName = GoodName(s.payment.name),
            amount = s.payment.amount,
            inStorage = game.StorageService.Main.GetAmount(s.payment.name),
            canPay = game.PaymentsService.CanPay(s),
            due = new { year = s.dueDate.year, season = s.dueDate.season.ToString() },
            dueIn = Json.R(game.CalendarService.GetSecondsLeftTo(s.dueDate)),
            penalty = penalty != null ? new { effect = penalty.Name, displayName = Text(() => penalty.DisplayName), description = Text(() => penalty.Description) } : null,
            type = model != null ? Text(() => model.typeLabel.displayName.Text) : null,
            source = model != null ? Text(() => model.sourceLabel.displayName.Text) : null,
            auto = s.autoPaymentType.ToString(),
        };
    }

    /// <summary>GET /payments: each payment as its slot in the payments popup shows it.</summary>
    public static object Status(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        return new
        {
            note = "a payment is goods an effect asks for by its due date (the start of that season); unpaid, its penalty applies. payment_pay pays it now with " +
                   "its slot's button; payment_auto sets its dropdown: None (pay by hand), Instant (as soon as the goods are in store), End (at the due date)",
            payments = States(game).Select((s, i) => Describe(game, s, i)).ToList(),
        };
    }

    private static IEnumerator OpenPopup(IGameServices game, Action<PaymentsPopup> opened)
    {
        PaymentsPopup popup = Ui.Shown<PaymentsPopup>().FirstOrDefault();
        if (popup == null)
        {
            game.GameBlackboardService.PaymentsPopupRequested.OnNext(true);
            float start = Time.realtimeSinceStartup;
            while ((popup = Ui.Shown<PaymentsPopup>().FirstOrDefault()) == null && Time.realtimeSinceStartup - start < 3f)
            {
                yield return null;
            }
        }

        for (int i = 0; i < 5; i++)
        {
            yield return null;
        }

        opened(popup);
    }

    /// <summary>POST /payments/pay {payment} and /payments/auto {payment, mode}: through the payment's slot in the payments popup.</summary>
    public static IEnumerator Act(HttpRequest request, Action<HttpResponse> respond, bool pay)
    {
        IGameServices game;
        PaymentState state;
        AutoPaymentType mode = AutoPaymentType.None;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, pay ? "paying a payment" : "setting a payment's automatic payment");
            ConstructionTools.RequireInput();
            int index = request.Int("payment", 0);
            List<PaymentState> states = States(game);
            state = index >= 0 && index < states.Count ? states[index] : throw new ApiException(400, $"payment {index}: there are {states.Count} (payments_status)");
            if (pay && !game.PaymentsService.CanPay(state))
            {
                throw new ApiException(409, $"the storage holds {game.StorageService.Main.GetAmount(state.payment.name)} of the {state.payment.amount} {GoodName(state.payment.name)} asked");
            }

            if (!pay)
            {
                string m = request.Str("mode") ?? throw new ApiException(400, "give {mode}: None, Instant or End");
                mode = Enum.TryParse(m, true, out AutoPaymentType t) ? t : throw new ApiException(400, $"mode '{m}': None, Instant or End");
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        bool wasOpen = Ui.Shown<PaymentsPopup>().Any();
        PaymentsPopup popup = null;
        yield return OpenPopup(game, p => popup = p);
        PaymentSlot slot = popup?.slots.FirstOrDefault(s => s != null && s.gameObject.activeInHierarchy && s.state == state);
        if (slot == null)
        {
            respond(HttpResponse.Error(409, "the payments popup did not show that payment (ui_status)"));
            yield break;
        }

        object before = Describe(game, state, States(game).IndexOf(state));
        if (pay)
        {
            if (!slot.button.interactable)
            {
                respond(HttpResponse.Error(409, "the slot's Pay button is off"));
                yield break;
            }

            slot.button.onClick.Invoke();
        }
        else
        {
            slot.OnTypeChanged(mode);
        }

        yield return null;
        if (!wasOpen && Ui.Shown<PaymentsPopup>().Any())
        {
            popup.Hide();
        }

        respond(HttpResponse.Json(new
        {
            done = pay ? "paid" : $"auto {mode}",
            before,
            payments = States(game).Select((s, i) => Describe(game, s, i)).ToList(),
        }));
    }

    /// <summary>POST /ui/decision {confirm}: the game's question on screen (DecisionPopup) answered with its Confirm or Cancel button.</summary>
    public static IEnumerator Decision(HttpRequest request, Action<HttpResponse> respond)
    {
        DecisionPopup question = Ui.Shown<DecisionPopup>().FirstOrDefault();
        if (question == null)
        {
            respond(HttpResponse.Error(409, "no question (DecisionPopup) is on screen"));
            yield break;
        }

        if (!request.Has("confirm"))
        {
            respond(HttpResponse.Error(400, $"give {{confirm: true|false}} for '{Text(() => question.titleText.text)}': {Text(() => question.descText.text)}"));
            yield break;
        }

        // Its buttons add their listeners in Start: give a question that just came a few frames
        for (int i = 0; i < 3; i++)
        {
            yield return null;
        }

        string title = Text(() => question.titleText.text), text = Text(() => question.descText.text);
        bool confirm = request.Bool("confirm", false);
        (confirm ? question.confirmButton : question.cancelButton).onClick.Invoke();
        for (int i = 0; i < 3; i++)
        {
            yield return null;
        }

        respond(HttpResponse.Json(new { answered = confirm ? "Confirm" : "Cancel", title, text, ui = Ui.Status() }));
    }
}
