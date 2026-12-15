-- Necropolis v1.0.5: Rebalance spawn weights for Copy, Fracture, Split, and Mirror crafting modifiers.

UPDATE "necropolis_crafting_mod_weights" SET "spawn_weight" = 450 WHERE "mod_id" = 'AdditionalItemChance';
UPDATE "necropolis_crafting_mod_weights" SET "spawn_weight" = 160 WHERE "mod_id" = 'Fracture';
UPDATE "necropolis_crafting_mod_weights" SET "spawn_weight" = 160 WHERE "mod_id" = 'Split';
UPDATE "necropolis_crafting_mod_weights" SET "spawn_weight" = 70  WHERE "mod_id" = 'Mirror';
