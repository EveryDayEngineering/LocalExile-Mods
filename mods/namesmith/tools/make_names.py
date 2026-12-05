#!/usr/bin/env python3
"""Writes names.json, the word lists and patterns Namesmith builds names from. Edit names.json itself to add your own
words; this script only makes the lists the mod ships with (run it to start over)."""
import json, os
W = lambda s: sorted(set(s.split()))
P = lambda *rows: [{"weight": w, "text": t} for w, t in rows]
adjective = W("""Ancient Ashen Baleful Barbed Bitter Blackened Blazing Bleak Blessed Blighted Blooded Boundless Brazen Brooding
Broken Burnished Callous Carrion Celestial Cinder Cloven Cold Corrupt Crimson Crooked Cruel Cursed Damned Dawnlit Dire
Dismal Divine Dolorous Dread Drowned Dusken Eldritch Elder Embered Empyrean Endless Enduring Fallen Famished Fated Feral
Fervent Festering Fickle Forsaken Frostbound Frozen Furious Gallows Gaunt Ghastly Gilded Glacial Gleaming Glorious Gnarled
Gory Grave Grim Grinning Hallowed Harrowed Haunted Hollow Howling Hungering Immortal Infernal Iron Jagged Keening Kindled
Lamenting Last Lightless Lonely Lost Lurid Maddened Malign Merciless Midnight Mirthless Molten Moonlit Mournful Nameless
Nether Obsidian Ominous Pale Penitent Petrified Phantom Pitiless Primal Profane Quiet Radiant Ragged Raging Ravenous
Reckless Relentless Restless Riven Rotting Ruined Runed Ruthless Sable Sacred Sanguine Savage Scarred Scorched Screaming
Searing Serrated Severed Shattered Shrouded Silent Sinister Smouldering Sodden Solemn Sorrowful Spectral Starless
Stormwrought Sullen Sunken Sundered Tainted Tarnished Tempered Thirsting Thorned Thundering Timeless Tireless Torn
Tortured Twilight Twisted Umbral Unbroken Undying Unforgiven Unhallowed Unquiet Vagrant Vengeful Venomed Vile Violent
Wailing Wandering Wasted Watchful Weeping Wicked Wild Winterborn Withered Woeful Wrathful Wretched Zealous""")
abstract = W("""Agony Ambition Anguish Ash Atonement Avarice Betrayal Blight Bloodshed Carnage Chaos Cinders Conquest Contempt
Corruption Courage Cruelty Damnation Dawn Decay Defiance Delirium Deliverance Desolation Despair Devotion Discord Dominion
Doom Dread Dusk Echoes Embers Enmity Eternity Exile Faith Famine Fate Fervour Folly Fortune Frenzy Fury Glory Gloom Grace
Greed Grief Hatred Havoc Heresy Hunger Hubris Infamy Insight Ire Judgement Lament Legend Lies Longing Loss Madness Malice
Mercy Midnight Misery Mourning Nightmares Oblivion Omens Pain Penance Pestilence Plague Pride Prophecy Rage Rapture Ravage
Reckoning Redemption Regret Remorse Reprisal Retribution Ruin Sacrifice Scorn Secrets Shadows Silence Sins Slaughter
Solitude Sorrow Spite Storms Strife Suffering Temptation Terror Thorns Thunder Torment Tragedy Treachery Triumph Twilight
Tyranny Valour Vengeance Venom Vigil Violence Virtue Want War Whispers Winter Woe Wrath Zeal""")
being = W("""Abyss Archon Apostate Beast Betrayer Butcher Carrion Colossus Conqueror Crone Deep Deceiver Depths Devourer Dragon
Drowned Eclipse Emperor Exile Executioner Fallen Flayer Forsaken Gallows Glutton Gravekeeper Harbinger Heretic Hermit
Hollow Horde Hunter Inquisitor Jackal King Leviathan Lich Maggot Martyr Maw Moon Mother Nameless Oracle Pariah Penitent
Pilgrim Plaguebearer Prophet Queen Raven Reaver Revenant Sentinel Serpent Shepherd Siren Sleeper Spider Stag Storm
Stranger Sun Templar Titan Traitor Tyrant Usurper Vagabond Vulture Warden Watcher Widow Witch Wolf Worm Wretch Zealot""")
front = W("""Ash Bane Barrow Bile Bitter Black Blight Blood Bone Brine Carrion Cinder Corpse Crow Dark Dawn Dead Death Dire Doom
Dread Dusk Ember Fear Fell Fire Flesh Foe Frost Gall Ghost Gloom Gore Grave Grief Grim Gut Hate Havoc Heart Hell Hex Hoar
Hollow Honour Horror Iron Kin Light Mind Mire Moon Mourn Night Oath Pain Pale Plague Rage Rat Raven Rime Rot Ruin Rune
Sable Scar Shade Sin Skull Sky Slag Sorrow Soul Spine Spirit Spite Star Steel Stone Storm Sun Thorn Tomb Venom Viper Void
War Winter Woe Worm Wrath Wyrm""")
back = W("""bane bite blight bloom bound brand breaker bringer burn caller carver claw cleaver crown crush curse cutter dirge
drinker eater edge fall fang feast fist flayer forge gaze gnaw grasp grave grin grip harrow heart hew hold howl hunger
keeper kiss knell lash maw mark mourn pact piercer reach reaper render rend roar scar scourge seeker shade shard shatter
shriek song sorrow spell spike spite splitter stalker sting strike sunder tear thirst thorn tongue vow wail ward weaver
whisper wound wrath""")
start = W("""Ab Ag Al Am An Ar As Az Bal Bel Bor Bra Cal Cor Cru Dae Dar Dol Dra Eb Ek El Er Fen Gar Gol Gor Gra Hal Har Hek
Ik Il Ir Ix Jor Kal Kar Kel Khor Kor Kra Lor Mal Mar Mor Mur Nal Nar Ner Nor Og Ol Or Oth Rak Ral Rath Rax Rhu Sar Sel
Ser Shar Skar Sol Sul Tar Tel Thal Thar Tor Tul Ul Um Ur Uz Val Var Vel Ver Vor Vul Xal Xar Yor Zar Zel Zor Zul""")
middle = W("""a ae ag al an ar ath az e ek el en er esh i ia ik il im ir o og ol on or oth u ul un ur ush y yr""")
end = W("""ak al an ar as ash ath ax az dar dor drak eth gar gash goth grim ion ir is ix kar kesh khan lak lor mar mir moth
nak nar nax nir noth on or os oth rak rath rax rik ron rus sar seth shar tar thas thul tor tus ul un ur us var vax vor
xar xis yth zar zeth zor""")
noun = {
 "sword": "Blade Sabre Edge Brand Cutter Fang Falchion Razor Longblade Reaver Cleaver Steel Tongue Warblade Glaive Kiss",
 "axe": "Axe Cleaver Hewer Splitter Chopper Reaver Bite Beak Edge Sunderer Butcher Headsman Hatchet Felling Crescent",
 "mace": "Mace Maul Hammer Bludgeon Crusher Breaker Gavel Cudgel Star Knell Tenderiser Ram Anvil Mallet Batter",
 "sceptre": "Sceptre Rod Crook Gavel Cry Call Knell Sermon Decree Authority Word Tithe Verdict Mandate",
 "bow": "Bow Longbow Thirst Wing Horn Branch Arch Stinger Volley Rain Flight Song Breath Gale Harp Sinew",
 "staff": "Staff Pole Spire Mast Branch Pillar Beam Crook Roost Cane Bough Lance Conduit Pike Chant",
 "wand": "Wand Rod Spire Needle Thorn Bite Bristle Barb Goad Scratch Call Song Splinter Twig Finger",
 "dagger": "Dagger Shank Spike Stinger Skewer Needle Fang Sever Thorn Gutter Kris Sliver Scratch Whisper Tooth",
 "claw": "Claw Talon Fist Paw Rake Ripper Scratch Bite Roar Grasp Hook Mauler Spur Gouge Slicer",
 "shield": "Shield Bulwark Aegis Ward Rampart Guard Barrier Bastion Tower Wall Refuge Rock Carapace Watch Span",
 "helmet": "Helm Crown Visage Mask Cowl Hood Brow Crest Veil Glance Dome Peak Horn Skull Shroud Halo Gaze",
 "gloves": "Gloves Grasp Grip Hands Fist Touch Clutches Mitts Claws Fingers Hold Paw Knuckles Caress Palm",
 "boots": "Boots Tread Stride Pace Track Trail Spur Hoof Step Road Sole March Dash League Urge Slippers",
 "body": "Mail Plate Coat Hide Shell Pelt Carapace Cloak Shroud Mantle Skin Jack Wrap Vestment Suit Keep Sanctuary Robe",
 "ring": "Ring Band Loop Coil Circle Knot Eye Finger Grip Hold Knuckle Whorl Nail Turn Spiral Seal",
 "amulet": "Amulet Talisman Charm Pendant Locket Choker Collar Torc Idol Medallion Heart Noose Braid Scarab Rosary",
 "belt": "Belt Girdle Sash Cord Strap Bind Buckle Tether Leash Lash Harness Clasp Snare Lock Shackle",
 "quiver": "Quiver Bolt Barb Flight Arrow Spike Thirst Fletch Skewer Needle Rod Shot Dart Stinger",
 "jewel": "Jewel Gem Shard Eye Spark Tear Heart Ember Bloom Sliver Mote Prism Seed Facet Glimmer Kernel",
 "default": "Relic Token Gift Burden Remnant Legacy Keepsake Memento Prize Heirloom Trophy Vestige Oath Secret",
}
classes = {"sword": ["sword"], "axe": ["axe"], "mace": ["mace"], "sceptre": ["sceptre"], "bow": ["bow"],
 "staff": ["staff", "stave"], "wand": ["wand"], "dagger": ["dagger"], "claw": ["claw"], "shield": ["shield"],
 "helmet": ["helmet"], "gloves": ["glove"], "boots": ["boot"], "body": ["body"], "ring": ["ring"],
 "amulet": ["amulet"], "belt": ["belt"], "quiver": ["quiver"], "jewel": ["jewel"]}
epithet = W("""Accursed Ashen Befouled Bleak Bloodless Bloodsoaked Boneless Broken Butcher Cannibal Carver Conqueror Corrupted
Craven Cruel Damned Defiler Deathless Deceiver Defiant Devourer Dreaded Drowned Eternal Exiled Eyeless Faceless Faithless
Fallen Famished Feared Filthy Flayed Forgotten Forsaken Foul Gaunt Gluttonous Godless Gorged Grim Harrower Hateful
Heartless Hollow Hungry Impaler Infamous Insatiable Joyless Lawless Lightless Mad Maimed Malevolent Merciless Mournful
Nameless Oathbreaker Ancient Pitiless Plagued Profane Putrid Rabid Ravager Relentless Reviled Rotten Ruthless Savage
Scarred Scourge Shunned Silent Sleepless Soulless Spiteful Starved Tainted Tormented Tyrant Unbowed Unbroken Unclean
Undying Unforgiven Unhallowed Unseen Usurper Vengeful Vile Wicked Widowmaker Withered Wrathful Wretched""")
title = W("""Abbot Archon Baron Butcher Captain Champion Chieftain Elder Executioner Father Gaoler Headsman Herald High-Priest
Inquisitor Jarl Judge Keeper Lord Marshal Master Mother Old Overseer Praetor Prophet Reeve Saint Sister Brother Thane
Warden Warlord Widow""")
themes = {
 "undead": {"match": ["skeleton", "zombie", "undead", "ghost", "spectre", "wraith", "necromancer", "revenant", "lich", "mummy", "bone"],
   "epithet": W("Unburied Risen Restless Entombed Graveborn Deathless Bonepicker Tombwalker Unmourned Hollowed Rattling Mouldering Exhumed Unquiet")},
 "beast": {"match": ["beast", "rhoa", "ape", "monkey", "bear", "wolf", "hound", "tiger", "lion", "boar", "goat", "crab", "spider", "snake", "viper", "bird", "vulture", "rat", "ursa", "bull", "frog"],
   "epithet": W("Ravenous Feral Mangy Bristleback Maneater Packleader Rabid Bloodscent Gnawer Howler Stalker Lurker Thickhide Longtooth Prowler")},
 "demon": {"match": ["demon", "abyss", "fiend", "beyond", "breach", "hell", "imp", "kitava", "cultist"],
   "epithet": W("Hellborn Sinfed Soulflayer Tormentor Abyssal Blasphemer Unmaker Painbringer Despoiler Nethertongue Defiler Whisperer")},
 "construct": {"match": ["golem", "statue", "construct", "sentinel", "guardian", "totem", "robot", "automaton", "relic"],
   "epithet": W("Unyielding Rusted Tireless Ironbound Stonehearted Soulless Clockwork Graven Unmade Shattered Timeworn Voiceless")},
 "human": {"match": ["bandit", "exile", "soldier", "guard", "templar", "pirate", "cannibal", "karui", "maraketh", "eternal", "blackguard", "miner", "priest", "witch"],
   "epithet": W("Turncoat Cutthroat Deserter Kinslayer Branded Hanged Outcast Gallowsbait Perjurer Bloodhanded Zealot Thrice-Cursed Penniless")},
}
data = {
 "_help": "Namesmith's words. A pattern's {tokens} are replaced by a random word of that list; weight says how often a pattern is picked. Item tokens: {adjective} {abstract} {being} {noun} (by the item's kind) {compound} (a front + a back word) {name} (made of syllables). Monster tokens: {name} {epithet} {title} {compound}. Add, change or remove anything; a broken file falls back to the game's own names.",
 "items": {
   "patterns": P((22, "{adjective} {noun}"), (16, "{noun} of {abstract}"), (12, "{compound}"), (10, "The {adjective} {noun}"),
                 (9, "{name}'s {noun}"), (8, "{noun} of the {being}"), (7, "{compound} {noun}"), (6, "{adjective} {noun} of {abstract}"),
                 (5, "{abstract}'s {noun}"), (4, "{being}'s {noun}"), (3, "{noun} of the {adjective} {being}"), (3, "{name}'s {abstract}"),
                 (2, "The {being}'s {adjective} {noun}"), (2, "{compound}, {noun} of {abstract}")),
   "adjective": adjective, "abstract": abstract, "being": being, "front": front, "back": back,
   "start": start, "middle": middle, "end": end,
   "nouns": {k: W(v) for k, v in noun.items()}, "classes": classes,
 },
 "monsters": {
   "patterns": P((24, "{name} the {epithet}"), (14, "{name} {compound}"), (12, "{title} {name}"), (10, "{compound}"),
                 (9, "{name}, the {epithet}"), (8, "{title} {compound}"), (7, "{name} of the {being}"), (6, "{name} {compound} the {epithet}"),
                 (5, "{epithet} {name}"), (5, "{title} {name} the {epithet}")),
   "start": start, "middle": middle, "end": end, "front": front, "back": back, "being": being,
   "epithet": epithet, "title": title, "themes": themes, "themeChance": 45,
 },
}
out = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "names.json")
json.dump(data, open(out, "w"), indent=1)
i = data["items"]; m = data["monsters"]
print("items:", len(adjective), "adjectives,", len(abstract), "abstracts,", len(being), "beings,", len(front) * len(back), "compounds,",
      sum(len(v) for v in i["nouns"].values()), "nouns;", "monsters:", len(start) * (len(middle) + 1) * len(end), "names,", len(epithet), "epithets")
