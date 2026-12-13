-- Development-only sample data. Both accounts use "password1".
BEGIN;

DO $$
DECLARE
    seed_now timestamptz := CURRENT_TIMESTAMP;
    admin_id text;
    member_id text;
    admin_role_id text;
    member_role_id text;
    admin_created boolean := false;
    member_created boolean := false;
    cloud_id integer;
    description_field_id integer;
    first_tag_id integer;
    second_tag_id integer;
    dream_id integer;
    funding_round_id integer;
BEGIN
    INSERT INTO "AspNetRoles" ("Id", "Name", "NormalizedName", "ConcurrencyStamp")
    VALUES
        ('dev-seed-role-admin', 'Admin', 'ADMIN', '00000000-0000-0000-0000-000000000001'),
        ('dev-seed-role-member', 'Member', 'MEMBER', '00000000-0000-0000-0000-000000000002')
    ON CONFLICT DO NOTHING;

    SELECT "Id" INTO admin_role_id
    FROM "AspNetRoles"
    WHERE "NormalizedName" = 'ADMIN';

    SELECT "Id" INTO member_role_id
    FROM "AspNetRoles"
    WHERE "NormalizedName" = 'MEMBER';

    INSERT INTO "AspNetUsers" (
        "Id", "CreatedAtUtc", "Name", "UserName", "NormalizedUserName",
        "Email", "NormalizedEmail", "EmailConfirmed", "PasswordHash",
        "SecurityStamp", "ConcurrencyStamp", "TwoFactorEnabled", "LockoutEnd",
        "LockoutEnabled", "AccessFailedCount")
    VALUES (
        'dev-seed-admin', seed_now, 'Admin User', 'admin@dreams.com', 'ADMIN@DREAMS.COM',
        'admin@dreams.com', 'ADMIN@DREAMS.COM', true,
        'AQAAAAIAAYagAAAAEJUnFKHb2BODq7X4IJo/azFZUmiW8FYN1agRhymL1Wb5OyYh3JOdtLp9p99Wsh+2bQ==',
        '00000000-0000-0000-0000-000000000011',
        '00000000-0000-0000-0000-000000000012', false, null, false, 0)
    ON CONFLICT DO NOTHING
    RETURNING "Id" INTO admin_id;
    admin_created := FOUND;

    IF admin_id IS NULL THEN
        SELECT "Id" INTO admin_id
        FROM "AspNetUsers"
        WHERE "NormalizedEmail" = 'ADMIN@DREAMS.COM'
        ORDER BY "CreatedAtUtc"
        LIMIT 1;
    END IF;

    INSERT INTO "AspNetUsers" (
        "Id", "CreatedAtUtc", "Name", "UserName", "NormalizedUserName",
        "Email", "NormalizedEmail", "EmailConfirmed", "PasswordHash",
        "SecurityStamp", "ConcurrencyStamp", "TwoFactorEnabled", "LockoutEnd",
        "LockoutEnabled", "AccessFailedCount")
    VALUES (
        'dev-seed-user', seed_now, 'Test User', 'user@dreams.com', 'USER@DREAMS.COM',
        'user@dreams.com', 'USER@DREAMS.COM', true,
        'AQAAAAIAAYagAAAAEGXrVJhc1dWcmyBpoyhGNHhZ5q/vDX7Yh7GSqxbBEmWq47dDx67i5n22shdUsDSXyQ==',
        '00000000-0000-0000-0000-000000000021',
        '00000000-0000-0000-0000-000000000022', false, null, false, 0)
    ON CONFLICT DO NOTHING
    RETURNING "Id" INTO member_id;
    member_created := FOUND;

    IF member_id IS NULL THEN
        SELECT "Id" INTO member_id
        FROM "AspNetUsers"
        WHERE "NormalizedEmail" = 'USER@DREAMS.COM'
        ORDER BY "CreatedAtUtc"
        LIMIT 1;
    END IF;

    IF admin_id IS NULL OR member_id IS NULL
       OR admin_role_id IS NULL OR member_role_id IS NULL THEN
        RAISE EXCEPTION 'Could not find or create the development users and roles.';
    END IF;

    IF admin_created OR EXISTS (
        SELECT 1 FROM "AspNetUserRoles"
        WHERE "UserId" = admin_id AND "RoleId" = admin_role_id
    ) THEN
        INSERT INTO "AspNetUserRoles" ("UserId", "RoleId")
        VALUES (admin_id, admin_role_id)
        ON CONFLICT DO NOTHING;
    END IF;

    IF member_created OR EXISTS (
        SELECT 1 FROM "AspNetUserRoles"
        WHERE "UserId" = member_id AND "RoleId" = member_role_id
    ) THEN
        INSERT INTO "AspNetUserRoles" ("UserId", "RoleId")
        VALUES (member_id, member_role_id)
        ON CONFLICT DO NOTHING;
    END IF;

    INSERT INTO "Cloud" (
        "CreatedAtUtc", "Name", "Slug", "TotalFundsAvailable", "TotalFundsSpent",
        "IsDeleted", "DreamCreatePeriodStartUtc", "DreamCreatePeriodEndUtc",
        "DreamEditDeadlineUtc", "SendDreamWelcomeEmail")
    VALUES (
        seed_now, 'test', 'test', 1000, 0, false, seed_now,
        seed_now + interval '7 days', seed_now + interval '10 days', false)
    ON CONFLICT DO NOTHING;

    SELECT "ID" INTO cloud_id
    FROM "Cloud"
    WHERE "Name" = 'test' AND NOT "IsDeleted";

    IF cloud_id IS NULL THEN
        RAISE EXCEPTION 'Could not find or create the development Cloud.';
    END IF;

    INSERT INTO "DreamApplicationField" ("CloudID", "Title", "MaxCharacters", "DisplayOrder")
    SELECT cloud_id, 'Description', 10000, 0
    WHERE NOT EXISTS (
        SELECT 1 FROM "DreamApplicationField"
        WHERE "CloudID" = cloud_id AND "DisplayOrder" = 0);

    SELECT "ID" INTO description_field_id
    FROM "DreamApplicationField"
    WHERE "CloudID" = cloud_id AND "DisplayOrder" = 0
    ORDER BY "ID"
    LIMIT 1;

    INSERT INTO "Tag" ("CreatedAtUtc", "Title", "CloudID")
    SELECT seed_now, 'test tag 1', cloud_id
    WHERE NOT EXISTS (
        SELECT 1 FROM "Tag" WHERE "CloudID" = cloud_id AND "Title" = 'test tag 1');

    INSERT INTO "Tag" ("CreatedAtUtc", "Title", "CloudID")
    SELECT seed_now, 'test tag 2', cloud_id
    WHERE NOT EXISTS (
        SELECT 1 FROM "Tag" WHERE "CloudID" = cloud_id AND "Title" = 'test tag 2');

    SELECT "ID" INTO first_tag_id
    FROM "Tag"
    WHERE "CloudID" = cloud_id AND "Title" = 'test tag 1'
    ORDER BY "ID"
    LIMIT 1;

    SELECT "ID" INTO second_tag_id
    FROM "Tag"
    WHERE "CloudID" = cloud_id AND "Title" = 'test tag 2'
    ORDER BY "ID"
    LIMIT 1;

    IF description_field_id IS NULL OR first_tag_id IS NULL OR second_tag_id IS NULL THEN
        RAISE EXCEPTION 'Could not find or create the development fields and tags.';
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM "Dream"
        WHERE "CloudID" = cloud_id AND "Name" = 'Test Dream' AND NOT "IsDeleted") THEN
        INSERT INTO "Dream" ("CreatedAtUtc", "Name", "Status", "CloudID", "IsDeleted")
        VALUES (seed_now, 'Test Dream', 3, cloud_id, false);
    END IF;

    SELECT "ID" INTO dream_id
    FROM "Dream"
    WHERE "CloudID" = cloud_id AND "Name" = 'Test Dream' AND NOT "IsDeleted"
    ORDER BY "ID"
    LIMIT 1;

    IF dream_id IS NULL THEN
        RAISE EXCEPTION 'Could not find or create the development Dream.';
    END IF;

    INSERT INTO "DreamApplicationAnswer" ("DreamID", "FieldID", "Value")
    VALUES (
        dream_id,
        description_field_id,
        'This is a test dream used for development and testing purposes.')
    ON CONFLICT ("DreamID", "FieldID") DO NOTHING;

    INSERT INTO "DreamTag" ("DreamID", "TagsID")
    VALUES (dream_id, first_tag_id)
    ON CONFLICT DO NOTHING;

    IF NOT EXISTS (
        SELECT 1 FROM "Dreamer"
        WHERE "DreamID" = dream_id AND "UserID" = member_id) THEN
        INSERT INTO "Dreamer" ("DreamID", "UserID", "IsMainDreamer")
        VALUES (dream_id, member_id, true);
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM "AspNetUserClaims"
        WHERE "UserId" = admin_id AND "ClaimType" = 'JoinedCloud'
          AND "ClaimValue" = cloud_id::text) THEN
        INSERT INTO "AspNetUserClaims" ("UserId", "ClaimType", "ClaimValue")
        VALUES (admin_id, 'JoinedCloud', cloud_id::text);
        INSERT INTO "Wallet" ("CreatedAtUtc", "UserID", "CloudID", "Balance")
        VALUES (seed_now, admin_id, cloud_id, 0)
        ON CONFLICT ("UserID", "CloudID") DO NOTHING;
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM "AspNetUserClaims"
        WHERE "UserId" = member_id AND "ClaimType" = 'JoinedCloud'
          AND "ClaimValue" = cloud_id::text) THEN
        INSERT INTO "AspNetUserClaims" ("UserId", "ClaimType", "ClaimValue")
        VALUES (member_id, 'JoinedCloud', cloud_id::text);
        INSERT INTO "Wallet" ("CreatedAtUtc", "UserID", "CloudID", "Balance")
        VALUES (seed_now, member_id, cloud_id, 0)
        ON CONFLICT ("UserID", "CloudID") DO NOTHING;
    END IF;
END
$$;

COMMIT;
