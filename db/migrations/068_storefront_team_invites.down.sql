DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM team_member_invites) THEN
        RAISE EXCEPTION 'Cannot roll back migration 068: team invites would be lost.';
    END IF;
    IF EXISTS (SELECT 1 FROM customer_accounts WHERE team_role = 'Member') THEN
        RAISE EXCEPTION 'Cannot roll back migration 068: invited team-member role assignments would be lost.';
    END IF;
END $$;

DROP TRIGGER IF EXISTS trg_team_member_invites_refs_same_tenant ON team_member_invites;
DROP FUNCTION IF EXISTS assert_team_invite_refs_same_tenant();
DROP TABLE IF EXISTS team_member_invites;
ALTER TABLE customer_accounts
    DROP CONSTRAINT IF EXISTS chk_customer_accounts_team_role,
    DROP COLUMN IF EXISTS team_role;
