-- Sour Grapes (19853121, Annex trough monster in 0x01CD variation 2): give it a model whose collision sphere is centred.
--
-- Why: it used the Grapes food item's model (setup 0x020000F3), whose only collision sphere sits 0.13 m to the side
-- of the object's origin - further out than its own 0.1 m radius (0.16 m at Sour Grapes' scale 1.2). When a move
-- fails, the server still applies the new heading (PhysicsObj.UpdateObjectInternal), so turning swings the sphere
-- around the origin; next to a wall it swings into the wall, and from then on every move from that spot fails
-- ("avoided CurCell=null", retried every tick while it has a target - 17,243 prod log lines in 31 hours, all
-- Sour Grapes; the three other trough monsters, with centred spheres, never log it).
--
-- The Stuffed Grape Leaf model (0x0200060E) is the same size class with a centred sphere and keeps the grape theme.
-- Only new spawns change; ones already in the world keep the old model until they die or the landblock reloads.

UPDATE `weenie_properties_d_i_d` SET `value` = 0x0200060E /* Setup: Stuffed Grape Leaf */
WHERE `object_Id` = 19853121 AND `type` = 1;
