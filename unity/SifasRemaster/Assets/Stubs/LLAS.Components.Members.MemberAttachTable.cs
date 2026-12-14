// Hand-added stub (gen_stubs.py did not emit it): the asset BodyPartManager.attachTable points to on some outfits
// (ch0101_co0012, ch0108_co0054, ch0001_co0027, ...). Without a class of this name Unity logged "The referenced script
// (LLAS.Components.Members.MemberAttachTable) on this Behaviour is missing!" for each one. A ScriptableObject: the object has
// no GameObject ("Game Object '<null>'" in that warning).
// Fields from the bundles' typetree (ch0001_co0004_attach_materialcolor.asset): datas[] { string attachName; int attachType;
// replaceObjects[] { string replaceBindName; PPtr<Object> replaceObject } }. The tables are the colour variants of an outfit
// (m_suit_attach, 137 rows: "Fashionable Romance[P]" = the model of "Fashionable Romance" with attach "c1"); SuitAttach.Apply
// reads them. The element class names are not in the typetree (Unity matches serialized fields by name and type).
using System;
using System.Collections.Generic;
using UnityEngine;

namespace LLAS.Components.Members
{
    [Serializable] public partial class MemberAttachTable : ScriptableObject
    {
        public List<MemberAttachData> datas;
    }

    [Serializable] public class MemberAttachData
    {
        public string attachName;
        public int attachType;
        public List<MemberAttachObject> replaceObjects;
    }

    [Serializable] public class MemberAttachObject
    {
        public string replaceBindName;
        public UnityEngine.Object replaceObject;
    }
}
