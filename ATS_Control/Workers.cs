using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Eremite;
using Eremite.Buildings;
using Eremite.Characters;
using Eremite.Characters.Villagers;
using Eremite.Model;
using Eremite.Services;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// B-18: workers, as the building panel's worker slots and the woodcutters' HUD button set them. A slot clicked with a race picked
/// takes that race's default villager (VillagersService.GetDefaultProfessionVillager, the game's own pick among the free ones) into
/// the workplace, replacing a villager of another race; a right click (or the radial menu's removal) frees it. The HUD button adds
/// one woodcutter to the camp with the fewest (the race with the camp's speciality first), takes one from the camp with the most, or
/// frees them all.
/// </summary>
internal static class WorkerTools
{
    private static Building Find(IGameServices game, HttpRequest request)
    {
        int id = request.Has("id") ? request.Int("id", 0) : throw new ApiException(400, "give {id} (buildings_list)");
        return game.BuildingsService.Buildings.Values.Concat(game.BuildingsService.Constructions.Values).FirstOrDefault(b => b != null && b.Id == id)
               ?? throw new ApiException(404, $"no building with id {id} (buildings_list)");
    }

    private static ProductionBuilding Workplace(IGameServices game, HttpRequest request)
    {
        Building b = Find(game, request);
        if (b is not ProductionBuilding p || !BuildingTools.HasWorkplaces(p))
        {
            throw new ApiException(409, $"{b.ModelName} (id {b.Id}) has no worker slots");
        }

        return p;
    }

    private static Settings Settings => Eremite.Controller.MainController.Instance.Settings;

    /// <summary>The race a request names (model, display or plural name, or part of one), among the races revealed here.</summary>
    private static RaceModel Race(IGameServices game, string name)
    {
        List<RaceModel> races = Settings.Races.Where(r => game.RacesService.IsRevealed(r)).ToList();
        RaceModel race = races.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase) ||
                                                   string.Equals(r.displayName.Text, name, StringComparison.OrdinalIgnoreCase) ||
                                                   string.Equals(r.pluralName.Text, name, StringComparison.OrdinalIgnoreCase))
                         ?? races.FirstOrDefault(r => r.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                      r.displayName.Text.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
        return race ?? throw new ApiException(404, $"no race '{name}' here: " + string.Join(", ", races.Select(r => r.Name)));
    }

    /// <summary>Races whose speciality (a characteristic) names one of the building's tags: the radial menu shows its icon on them.</summary>
    private static bool HasSpeciality(RaceModel race, Building building) =>
        building.BuildingModel.tags.Any(tag => race.characteristics.Any(c => c.tag == tag));

    private static object Free(IGameServices game, Building building) => Settings.Races.Where(r => game.RacesService.IsRevealed(r) && game.VillagersService.Races.ContainsKey(r.Name))
        .Select(r => new
        {
            race = r.Name,
            free = game.VillagersService.GetDefaultProfessionAmount(r.Name),
            speciality = HasSpeciality(r, building) ? true : (bool?)null,
        }).ToList();

    private static object Answer(IGameServices game, ProductionBuilding p, object done) => new
    {
        id = p.Id,
        building = p.ModelName,
        done,
        workers = BuildingTools.Workers(game, p),
        freeByRace = Free(game, p),
    };

    private static Actor ActorAt(IGameServices game, ProductionBuilding p, int slot) =>
        p.Workers[slot] != 0 && game.ActorsService.HasActor(p.Workers[slot]) ? game.ActorsService.GetActor(p.Workers[slot]) : null;

    /// <summary>
    /// POST /workers/assign: {race} into building {id}'s empty slots, {count} of them from {slot} on (default 0), as clicks on its worker
    /// slots with that race picked; a {slot} held by another race's villager is given to {race} (that villager freed). Without {race}
    /// the race with the building's speciality and free villagers comes first, then the one with the most free.
    /// </summary>
    public static IEnumerator Assign(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game;
        ProductionBuilding p;
        RaceModel race;
        List<int> slots;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "assigning workers");
            ConstructionTools.RequireInput();
            p = Workplace(game, request);
            race = request.Str("race") is { } name
                ? Race(game, name)
                : Settings.Races.Where(r => game.RacesService.IsRevealed(r) && game.VillagersService.Races.ContainsKey(r.Name) && game.VillagersService.GetDefaultProfessionAmount(r.Name) > 0)
                      .OrderByDescending(r => HasSpeciality(r, p)).ThenByDescending(r => game.VillagersService.GetDefaultProfessionAmount(r.Name)).FirstOrDefault()
                  ?? throw new ApiException(409, "no free villagers (villagers_status)");
            int start = request.Has("slot") ? request.Int("slot", 0) : 0;
            if (start < 0 || start >= p.Workplaces.Length)
            {
                throw new ApiException(400, $"slot {start}: {p.ModelName} has slots 0 to {p.Workplaces.Length - 1}");
            }

            int count = Math.Max(1, request.Int("count", 1));
            // The slots a click with this race would change: a given slot whatever holds it, else the empty ones from there on (AssaignAllEmptyWith's order)
            slots = request.Has("slot") && count == 1
                ? [start]
                : Enumerable.Range(0, p.Workplaces.Length).Select(i => (i + start) % p.Workplaces.Length).Where(p.IsWorkplaceFree).Take(count).ToList();
            if (slots.Count == 0)
            {
                throw new ApiException(409, $"{p.ModelName} (id {p.Id}) has no empty slot (workers_unassign first)");
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        List<object> done = new();
        foreach (int slot in slots)
        {
            Actor actor = ActorAt(game, p, slot);
            if (actor != null && actor.IsBoundToWorkplace)
            {
                done.Add(new { slot, refused = "its worker is bound to the workplace" });
                continue;
            }

            if (actor is Villager v && v.raceModel == race)
            {
                done.Add(new { slot, unchanged = $"already a {race.Name}" });
                continue;
            }

            if (game.VillagersService.GetDefaultProfessionAmount(race.Name) <= 0)
            {
                done.Add(new { slot, refused = $"no free {race.Name}" });
                break;
            }

            if (actor is Villager other)
            {
                game.VillagersService.ReleaseFromProfession(other);
            }

            Villager villager = game.VillagersService.GetDefaultProfessionVillager(race.Name, p);
            game.VillagersService.SetProfession(villager, p.Profession, p, slot);
            done.Add(new { slot, villager = villager.Id, race = race.Name, replaced = actor?.Id });
            // The panel's "assign to every empty slot" waits 0.25 s between villagers
            float until = Time.realtimeSinceStartup + 0.25f;
            while (slots.Count > 1 && Time.realtimeSinceStartup < until)
            {
                yield return null;
            }
        }

        respond(HttpResponse.Json(Answer(game, p, done)));
    }

    /// <summary>POST /workers/unassign: building {id}'s worker in {slot} freed, as a right click on the slot, or every worker with {all: true}.</summary>
    public static object Unassign(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "unassigning workers");
        ConstructionTools.RequireInput();
        ProductionBuilding p = Workplace(game, request);
        if (request.Bool("all", false))
        {
            int before = p.CountWorkers();
            p.UnassaignAllWorkers();
            return Answer(game, p, new { freed = before - p.CountWorkers() });
        }

        int slot = request.Has("slot") ? request.Int("slot", 0) : throw new ApiException(400, "give {slot} (building_status's place) or {all: true}");
        if (slot < 0 || slot >= p.Workplaces.Length)
        {
            throw new ApiException(400, $"slot {slot}: {p.ModelName} has slots 0 to {p.Workplaces.Length - 1}");
        }

        Actor actor = ActorAt(game, p, slot) ?? throw new ApiException(409, $"slot {slot} is empty");
        if (actor.IsBoundToWorkplace || actor is not Villager villager)
        {
            throw new ApiException(409, $"slot {slot}'s worker is bound to the workplace: the game does not free it");
        }

        game.VillagersService.ReleaseFromProfession(villager);
        return Answer(game, p, new { freed = villager.Id, race = villager.Race });
    }

    /// <summary>
    /// POST /workers/woodcutters: the woodcutters' HUD button: {action: "add"} (right click: one free villager into the camp with the
    /// fewest, the camp's speciality race first), "remove_one" (middle click: one from the camp with the most), "remove_all" (left click).
    /// </summary>
    public static object Woodcutters(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "assigning woodcutters");
        ConstructionTools.RequireInput();
        List<Camp> camps = game.BuildingsService.Camps.Values.Where(c => c != null).ToList();
        int Count() => game.VillagersService.GetProfessionCountWithUnfinished(game.BiomeService.CurrentBiome.hostility.woodcutterProfession.Name);
        int places = camps.Sum(c => c.Workplaces.Length);
        string action = request.Str("action") ?? throw new ApiException(400, "give {action}: add, remove_one or remove_all");
        object done;
        switch (action)
        {
            case "add":
            {
                if (game.VillagersService.GetDefaultProfessionAmount() <= 0 || Count() >= places)
                {
                    throw new ApiException(409, game.VillagersService.GetDefaultProfessionAmount() <= 0 ? "no free villagers" : $"every camp slot is taken ({Count()} of {places})");
                }

                Camp camp = camps.OrderBy(c => c.CountWorkers()).First();
                RaceModel race = game.RacesService.Races.OrderByDescending(r => HasSpeciality(r, camp)).First(r => game.VillagersService.GetDefaultProfessionAmount(r.Name) > 0);
                Villager villager = game.VillagersService.GetDefaultProfessionVillager(race.Name, camp);
                game.VillagersService.SetProfession(villager, camp.Profession, camp, Array.IndexOf(camp.Workers, 0));
                done = new { added = villager.Id, race = race.Name, camp = camp.Id };
                break;
            }
            case "remove_one":
            {
                Camp camp = camps.OrderByDescending(c => c.CountWorkers()).FirstOrDefault(c => c.CountWorkers() > 0) ?? throw new ApiException(409, "no woodcutters");
                int id = camp.Workers.First(w => game.VillagersService.IsAlive(w));
                game.VillagersService.ReleaseFromProfession(game.VillagersService.GetVillager(id));
                done = new { removed = id, camp = camp.Id };
                break;
            }
            case "remove_all":
            {
                int before = Count();
                foreach (Camp camp in camps)
                {
                    foreach (int id in camp.Workers.Where(w => game.VillagersService.IsAlive(w)).ToList())
                    {
                        game.VillagersService.ReleaseFromProfession(game.VillagersService.GetVillager(id));
                    }
                }

                done = new { removed = before - Count() };
                break;
            }
            default:
                throw new ApiException(400, $"action '{action}': add, remove_one or remove_all");
        }

        return new
        {
            done,
            woodcutters = Count(),
            places,
            camps = camps.Select(c => new { id = c.Id, workers = c.CountWorkers(), places = c.Workplaces.Length }).ToList(),
            freeVillagers = game.VillagersService.GetDefaultProfessionAmount(),
        };
    }
}
