using System;
using System.Collections.Generic;

namespace Hearth.Model
{
    public sealed class UserInfo
    {
        public string Id = "";
        public string Username = "";
        public string DisplayName = "";
        public string AvatarColor = "#7c6cff";
        public string Avatar = "";
        public string Status = "offline";
        public string StatusMessage = "";

        public static UserInfo Parse(object node)
        {
            Dictionary<string, object> o = Json.Obj(node);
            if (o == null)
            {
                return null;
            }
            UserInfo u = new UserInfo();
            u.Id = Json.Str(o, "id");
            u.Username = Json.Str(o, "username");
            u.DisplayName = Json.Str(o, "displayName");
            u.AvatarColor = Json.Str(o, "avatarColor");
            u.Avatar = Json.Str(o, "avatar");
            u.Status = Json.Str(o, "status");
            u.StatusMessage = Json.Str(o, "statusMessage");
            if (u.Status.Length == 0)
            {
                u.Status = "offline";
            }
            return u;
        }

        public string Name
        {
            get { return DisplayName.Length > 0 ? DisplayName : Username; }
        }
    }

    public sealed class Attachment
    {
        public string Id = "";
        public string Filename = "";
        public string Mime = "";
        public long Size;
        public int Width;
        public int Height;
        public bool Encrypted;
        public string Envelope = "";

        public static Attachment Parse(object node)
        {
            Dictionary<string, object> o = Json.Obj(node);
            Attachment a = new Attachment();
            a.Id = Json.Str(o, "id");
            a.Filename = Json.Str(o, "filename");
            a.Mime = Json.Str(o, "mime");
            a.Size = Json.Long(o, "size");
            a.Width = (int)Json.Long(o, "width");
            a.Height = (int)Json.Long(o, "height");
            a.Encrypted = Json.Long(o, "encrypted") != 0;
            a.Envelope = Json.Str(o, "envelope");
            return a;
        }

        public bool IsImage(string effectiveMime)
        {
            return effectiveMime.StartsWith("image/");
        }
    }

    public sealed class LinkPreview
    {
        public string Url = "";
        public string Title = "";
        public string Description = "";
        public string Image = "";
        public string SiteName = "";

        public static LinkPreview Parse(object node)
        {
            Dictionary<string, object> o = Json.Obj(node);
            LinkPreview p = new LinkPreview();
            if (o == null) return p;
            p.Url = Json.Str(o, "url");
            p.Title = Json.Str(o, "title");
            p.Description = Json.Str(o, "description");
            p.Image = Json.Str(o, "image");
            p.SiteName = Json.Str(o, "siteName");
            return p;
        }
    }

    public sealed class Reaction
    {
        public string UserId = "";
        public string Emoji = "";
    }

    public sealed class Quote
    {
        public string Id = "";
        public string UserId = "";
        public string Body = "";
        public bool Deleted;
        /// <summary>Decrypted text, filled in by the session.</summary>
        public string Text = "";
    }

    public sealed class Msg
    {
        public string Id = "";
        public string RoomId = "";
        public string UserId = "";
        public string Body = "";
        public long CreatedAt;
        public long EditedAt;
        public long DeletedAt;
        public bool Forwarded;
        public Quote ReplyTo;
        public List<Attachment> Attachments = new List<Attachment>();
        public List<Reaction> Reactions = new List<Reaction>();
        public UserInfo User;

        // Filled by the session after decryption.
        public string Text = "";
        public bool Locked;
        public bool Failed;

        public bool Deleted
        {
            get { return DeletedAt != 0; }
        }

        public static Msg Parse(object node)
        {
            Dictionary<string, object> o = Json.Obj(node);
            if (o == null)
            {
                return null;
            }
            Msg m = new Msg();
            m.Id = Json.Str(o, "id");
            m.RoomId = Json.Str(o, "roomId");
            m.UserId = Json.Str(o, "userId");
            m.Body = Json.Str(o, "body");
            m.CreatedAt = Json.Long(o, "createdAt");
            m.EditedAt = Json.Long(o, "editedAt");
            m.DeletedAt = Json.Long(o, "deletedAt");
            m.Forwarded = Json.Bool(o, "forwarded");
            m.User = UserInfo.Parse(Json.Get(o, "user"));
            Dictionary<string, object> q = Json.Obj(Json.Get(o, "replyTo"));
            if (q != null)
            {
                m.ReplyTo = new Quote();
                m.ReplyTo.Id = Json.Str(q, "id");
                m.ReplyTo.UserId = Json.Str(q, "userId");
                m.ReplyTo.Body = Json.Str(q, "body");
                m.ReplyTo.Deleted = Json.Bool(q, "deleted");
            }
            List<object> atts = Json.Arr(Json.Get(o, "attachments"));
            if (atts != null)
            {
                foreach (object a in atts)
                {
                    m.Attachments.Add(Attachment.Parse(a));
                }
            }
            List<object> rs = Json.Arr(Json.Get(o, "reactions"));
            if (rs != null)
            {
                foreach (object r in rs)
                {
                    Dictionary<string, object> ro = Json.Obj(r);
                    Reaction re = new Reaction();
                    re.UserId = Json.Str(ro, "user_id");
                    re.Emoji = Json.Str(ro, "emoji");
                    m.Reactions.Add(re);
                }
            }
            return m;
        }
    }

    public sealed class RoomInfo
    {
        public string Id = "";
        public string Kind = "group";
        public string Name = "";
        public string Topic = "";
        public bool Encrypted;
        public string CreatedBy = "";
        /// <summary>Epoch ms when mute ends; -1 means until turned off; 0 means not muted.</summary>
        public long MutedUntil;
        public string NotifyLevel = "all";
        public long CreatedAt;
        public int Unread;
        public List<UserInfo> Members = new List<UserInfo>();
        public Msg LastMessage;
        public Dictionary<string, long> Reads = new Dictionary<string, long>();
        public List<Msg> Pinned = new List<Msg>();

        public static long NowMs()
        {
            return (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks / TimeSpan.TicksPerMillisecond;
        }

        public bool MutedNow()
        {
            return MutedUntil == -1 || (MutedUntil > 0 && MutedUntil > NowMs());
        }

        public static RoomInfo Parse(object node)
        {
            Dictionary<string, object> o = Json.Obj(node);
            if (o == null)
            {
                return null;
            }
            RoomInfo r = new RoomInfo();
            r.Id = Json.Str(o, "id");
            r.Kind = Json.Str(o, "kind");
            r.Name = Json.Str(o, "name");
            r.Topic = Json.Str(o, "topic");
            r.Encrypted = Json.Bool(o, "encrypted");
            r.CreatedBy = Json.Str(o, "createdBy");
            r.MutedUntil = Json.Long(o, "mutedUntil");
            string level = Json.Str(o, "notifyLevel");
            r.NotifyLevel = level.Length > 0 ? level : "all";
            r.CreatedAt = Json.Long(o, "createdAt");
            r.Unread = (int)Json.Long(o, "unread");
            List<object> members = Json.Arr(Json.Get(o, "members"));
            if (members != null)
            {
                foreach (object m in members)
                {
                    UserInfo u = UserInfo.Parse(m);
                    if (u != null)
                    {
                        r.Members.Add(u);
                    }
                }
            }
            r.LastMessage = Msg.Parse(Json.Get(o, "lastMessage"));
            List<object> reads = Json.Arr(Json.Get(o, "reads"));
            if (reads != null)
            {
                foreach (object x in reads)
                {
                    Dictionary<string, object> ro = Json.Obj(x);
                    r.Reads[Json.Str(ro, "userId")] = Json.Long(ro, "lastReadAt");
                }
            }
            List<object> pins = Json.Arr(Json.Get(o, "pinned"));
            if (pins != null)
            {
                foreach (object p in pins)
                {
                    Msg pm = Msg.Parse(p);
                    if (pm != null)
                    {
                        r.Pinned.Add(pm);
                    }
                }
            }
            return r;
        }

        /// <summary>The other person in a direct message, or null.</summary>
        public UserInfo Other(string meId)
        {
            foreach (UserInfo u in Members)
            {
                if (u.Id != meId)
                {
                    return u;
                }
            }
            return null;
        }

        public string Title(string meId)
        {
            if (Kind == "dm")
            {
                UserInfo o = Other(meId);
                return o != null ? o.Name : "Conversation";
            }
            return Name.Length > 0 ? Name : "Group";
        }
    }
}
