// Hand-added stub (gen_stubs.py did not emit it): the asset BodyPartManager.attachTable points to on some outfits
// (ch0101_co0012, ch0108_co0054, ch0001_co0027, ...). Without a class of this name Unity logged "The referenced script
// (LLAS.Components.Members.MemberAttachTable) on this Behaviour is missing!" for each one. A ScriptableObject: the object has
// no GameObject ("Game Object '<null>'" in that warning). No fields: the player reads nothing from it (attach points for
// props are not ported), and data the stub does not declare is skipped on load.
using System;
using UnityEngine;

namespace LLAS.Components.Members
{
    [Serializable] public partial class MemberAttachTable : ScriptableObject
    {
    }
}
