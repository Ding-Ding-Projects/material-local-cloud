using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.Iam;

public sealed partial class IamService
{
    private void RegisterInstanceProfiles()
    {
        _operations["CreateInstanceProfile"] = CreateInstanceProfile;
        _operations["GetInstanceProfile"] = c => [DescribeProfile(c, Profile(c), "InstanceProfile")];
        _operations["DeleteInstanceProfile"] = DeleteInstanceProfile;
        _operations["ListInstanceProfiles"] = c =>
        {
            Grant(c, $"arn:aws:iam::{c.AccountId}:instance-profile/*");
            var prefix = c.Query["PathPrefix"] ?? "/";
            return Page(c, "InstanceProfiles", Store(c).Read(s => s.List<InstanceProfileEntity>("instanceprofile")).Where(p => p.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList(), p => DescribeProfile(c, p, "member"));
        };
        _operations["ListInstanceProfilesForRole"] = c =>
        {
            var role = Load<RoleEntity>(c, "role", "Role");
            Grant(c, ArnOf(c, "role", role.Path, role.Name));
            return Page(c, "InstanceProfiles", Store(c).Read(s => s.List<InstanceProfileEntity>("instanceprofile")).Where(p => p.Roles.Contains(role.Name)).ToList(), p => DescribeProfile(c, p, "member"));
        };
        _operations["AddRoleToInstanceProfile"] = c => ChangeProfile(c, true);
        _operations["RemoveRoleFromInstanceProfile"] = c => ChangeProfile(c, false);
        _operations["TagInstanceProfile"] = c => ProfileTags(c, "tag");
        _operations["UntagInstanceProfile"] = c => ProfileTags(c, "untag");
        _operations["ListInstanceProfileTags"] = c => ProfileTags(c, "list");
    }

    private InstanceProfileEntity Profile(AwsContext c)
    {
        var name = c.Query.Required("InstanceProfileName");
        var profile = Store(c).Read(s => s.Get<InstanceProfileEntity>("instanceprofile", name)) ?? throw Missing($"Instance Profile {name}");
        Grant(c, ArnOf(c, "instance-profile", profile.Path, profile.Name));
        return profile;
    }

    private XElement DescribeProfile(AwsContext c, InstanceProfileEntity profile, string element)
    {
        var roles = Store(c).Read(s => profile.Roles.Select(r => s.Get<RoleEntity>("role", r)).OfType<RoleEntity>().ToList());
        var x = new XElement(element, new XElement("Path", profile.Path), new XElement("InstanceProfileName", profile.Name), new XElement("InstanceProfileId", profile.Id),
            new XElement("Arn", ArnOf(c, "instance-profile", profile.Path, profile.Name)), Date("CreateDate", profile.Created),
            new XElement("Roles", roles.Select(r => Describe(c, "role", "member", r))));
        if (profile.Tags.Count > 0) x.Add(TagList(profile.Tags));
        return x;
    }

    private object?[] CreateInstanceProfile(AwsContext c)
    {
        var profile = new InstanceProfileEntity { Name = CheckName(c.Query.Required("InstanceProfileName"), 128), Path = CheckPath(c.Query["Path"]), Id = CredentialStore.NewId("AIPA"), Created = c.Now };
        Grant(c, ArnOf(c, "instance-profile", profile.Path, profile.Name));
        foreach (var t in c.Query.Structures("Tags")) profile.Tags[t.Required("Key")] = t["Value"] ?? "";
        Store(c).Write(s =>
        {
            if (Find<InstanceProfileEntity>(s, "instanceprofile", profile.Name) is not null) throw Conflict($"Instance Profile {profile.Name} already exists.");
            s.Put("instanceprofile", profile.Name, profile);
        });
        return [DescribeProfile(c, profile, "InstanceProfile")];
    }

    private object?[] DeleteInstanceProfile(AwsContext c)
    {
        var profile = Profile(c);
        Store(c).Write(s =>
        {
            var current = s.Get<InstanceProfileEntity>("instanceprofile", profile.Name) ?? throw Missing("The instance profile");
            if (current.Roles.Count > 0) throw InUse("Cannot delete entity, must remove roles from instance profile first.");
            s.Delete("instanceprofile", profile.Name);
        });
        return [];
    }

    private object?[] ChangeProfile(AwsContext c, bool add)
    {
        var profile = Profile(c);
        var role = Load<RoleEntity>(c, "role", "Role");
        Store(c).Write(s =>
        {
            var current = s.Get<InstanceProfileEntity>("instanceprofile", profile.Name) ?? throw Missing("The instance profile");
            if (add)
            {
                if (current.Roles.Count >= 1) throw new AwsException("LimitExceeded", "Cannot exceed quota for InstanceSessionsPerInstanceProfile: 1", 409);
                current.Roles.Add(role.Name);
            }
            else if (!current.Roles.Remove(role.Name)) throw Missing($"The role {role.Name} in the instance profile");
            s.Put("instanceprofile", current.Name, current);
        });
        return [];
    }

    private object?[] ProfileTags(AwsContext c, string action)
    {
        var profile = Profile(c);
        return Store(c).Write(s =>
        {
            var current = s.Get<InstanceProfileEntity>("instanceprofile", profile.Name) ?? throw Missing("The instance profile");
            if (action == "tag") foreach (var t in c.Query.Structures("Tags")) current.Tags[t.Required("Key")] = t["Value"] ?? "";
            if (action == "untag") foreach (var k in c.Query.List("TagKeys")) current.Tags.Remove(k);
            if (current.Tags.Count > 50) throw new AwsException("LimitExceeded", "An entity can have at most 50 tags.", 409);
            if (action != "list") s.Put("instanceprofile", current.Name, current);
            return action == "list" ? new object?[] { TagList(current.Tags), new XElement("IsTruncated", "false") } : [];
        });
    }
}
