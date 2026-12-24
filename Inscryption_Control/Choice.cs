using System;
using System.Collections.Generic;
using System.Linq;

using DiskCardGame;

namespace UnityMcp.Control;

/// <summary>One thing that can be clicked for a pending decision, with a number and a name to pick it by.</summary>
internal sealed class Choice
{
    public string Kind;
    public string Label;
    public Dictionary<string, object> Details;
    public Action Act;

    public static Choice Click(string kind, string label, MainInputInteractable target, Dictionary<string, object> details = null) => new()
    {
        Kind = kind,
        Label = label,
        Details = details,
        Act = () => Clicks.Click(target, label),
    };

    public static object[] Describe(List<Choice> choices) => choices.Select((c, i) =>
    {
        Dictionary<string, object> entry = new() { ["choice"] = i + 1, ["kind"] = c.Kind, ["label"] = c.Label };
        if (c.Details != null)
        {
            foreach (KeyValuePair<string, object> pair in c.Details)
            {
                entry[pair.Key] = pair.Value;
            }
        }

        return (object)entry;
    }).ToArray();

    public static string Signature(List<Choice> choices) => string.Join("|", choices.Select(c => $"{c.Kind}/{c.Label}"));

    /// <summary>By number, by exact label, or by a part of the label or kind that only one has.</summary>
    public static Choice Find(List<Choice> choices, string wanted)
    {
        string open = string.Join("; ", choices.Select((c, i) => $"{i + 1}: {c.Label}"));
        if (string.IsNullOrWhiteSpace(wanted))
        {
            throw new ApiException(400, $"give 'choice': {open}");
        }

        if (int.TryParse(wanted, out int number))
        {
            return number >= 1 && number <= choices.Count ? choices[number - 1] : throw new ApiException(404, $"no choice {number}. Open: {open}");
        }

        string key = Words.Key(wanted);
        List<Choice> exact = choices.Where(c => Words.Key(c.Label) == key).ToList();
        if (exact.Count > 0)
        {
            return exact[0]; // two equal cards: either will do
        }

        List<Choice> partial = choices.Where(c => Words.Key(c.Label).Contains(key) || Words.Key(c.Kind) == key).ToList();
        return partial.Count == 1 || (partial.Count > 1 && partial.All(c => c.Label == partial[0].Label))
            ? partial[0]
            : throw new ApiException(partial.Count == 0 ? 404 : 409, $"'{wanted}' {(partial.Count == 0 ? "is not among the choices" : "fits more than one")}. Open: {open}");
    }

    public static object Pick(List<Choice> choices, string wanted)
    {
        Choice choice = Find(choices, wanted);
        choice.Act();
        return new { done = $"chose: {choice.Label}" };
    }
}
