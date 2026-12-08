namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// Private objects (2026-12-04; first one: the Projection of Silas, SilasProjection.cs): an object only one player can
    /// see or use. The rule sits where every link between two objects is made - ObjectMaint (known and visible objects, and
    /// the players who know an object) and Player.TrackObject (the CreateObject) - so no other player's server side ever links
    /// to a private object: their client is never sent it, and its movement, motions, effects and speech (all broadcast to
    /// the players who know it) never reach them either. Quest-gated objects (VisibleWithQuest) only hold back the
    /// CreateObject and leave the links in place; a private object that moves needs all of it held back. Not even admin
    /// vision shows another player's private object.
    /// </summary>
    partial class WorldObject
    {
        /// <summary>
        /// The guid of the one player who may see and use this object, or 0 for an object everyone may (all but private
        /// objects). Set by the object's own class and never stored, so nothing in the database can make an object private.
        /// </summary>
        public virtual uint PrivateToPlayer => 0;

        /// <summary>
        /// Whether two objects may know of each other as far as private objects go: an object private to a player is linked
        /// with that player and nothing else - no other player, no pet, no monster. Two objects that aren't private always
        /// may; so may an object and itself. A null side (no world object behind it) is never the player. Pure.
        /// </summary>
        public static bool PrivateAllows(WorldObject a, WorldObject b)
        {
            var privateA = a?.PrivateToPlayer ?? 0;
            var privateB = b?.PrivateToPlayer ?? 0;
            if (privateA == 0 && privateB == 0)
                return true;
            if (ReferenceEquals(a, b))
                return true;
            if (privateA != 0 && (b == null || b.Guid.Full != privateA))
                return false;
            if (privateB != 0 && (a == null || a.Guid.Full != privateB))
                return false;
            return true;
        }
    }
}
