import {
  Building2,
  HardDrive,
  KeyRound,
  type LucideIcon,
  Mail,
  Network,
  Paintbrush,
  PlugZap,
  RefreshCw,
  ToggleRight,
} from "lucide-react";
import type { ReactNode } from "react";
import { AppearanceSection } from "@/components/AppearanceSettings";
import { EmailSetupSection } from "@/components/EmailSetupSection";
import { FeaturesSection } from "@/components/FeaturesSection";
import { NetworkAccessSection } from "@/components/NetworkAccessSection";
import { OrganisationsSection } from "@/components/OrganisationsSection";
import { SignInProvidersSection } from "@/components/SignInProvidersSection";
import { StorageSection } from "@/components/StorageSection";
import { TrackerAppsSection } from "@/components/TrackerAppsSection";
import { UpdatesSection } from "@/components/UpdatesSection";
import type { Me } from "@/lib/api";

export interface SetupStep {
  /** Remembered on the server, to carry on from: keep them stable. */
  id: string;
  /** In the list of steps. */
  label: string;
  title: string;
  intro: string;
  icon: LucideIcon;
  render: () => ReactNode;
}

/**
 * The setup guide's steps, in order: the features first, since the rest depends on what's on. Each is the Admin
 * section itself. A step for a feature that's off is left out.
 */
export function setupSteps(me: Me): SetupStep[] {
  const steps: (SetupStep | false)[] = [
    {
      id: "features",
      label: "Features",
      title: "Pick what this server offers",
      intro:
        "Start from a preset, then turn single features on or off if you like. Page comments are always on. The next steps follow what you pick here.",
      icon: ToggleRight,
      render: () => <FeaturesSection />,
    },
    {
      id: "sign-in",
      label: "Sign-in",
      title: "How people sign in",
      intro:
        "Check the sign-in providers the server started with, and add your company's single sign-on (Okta, Entra ID or any OpenID Connect provider) if you use one.",
      icon: KeyRound,
      render: () => <SignInProvidersSection />,
    },
    {
      id: "network",
      label: "Network access",
      title: "Who can reach the server",
      intro:
        "Optional: only answer requests from your office or VPN networks. Leave it open if people sign in from anywhere.",
      icon: Network,
      render: () => <NetworkAccessSection />,
    },
    {
      id: "email",
      label: "Email",
      title: "Email",
      intro:
        "With a mail server set up, Pinmeld emails invitations and notifications. Without one, people still see notifications in the app.",
      icon: Mail,
      render: () => <EmailSetupSection />,
    },
    (me.features.issueTrackers || me.features.figma === true) && {
      id: "apps",
      label: "Connected apps",
      title: "Issue trackers and Figma",
      intro:
        "Register the apps people connect their own accounts to, so they can link comments to GitHub, GitLab, Jira, Linear or Azure DevOps issues and Figma designs.",
      icon: PlugZap,
      render: () => <TrackerAppsSection />,
    },
    {
      id: "storage",
      label: "Storage",
      title: "Storage",
      intro:
        "How much space screenshots, recordings, pictures and hosted sites may take up, in all and per organisation. No caps is fine to start with.",
      icon: HardDrive,
      render: () => <StorageSection scope={{}} />,
    },
    {
      id: "appearance",
      label: "Appearance",
      title: "Make it look like yours",
      intro: "Your accent colour, and how docs look unless an organisation chooses otherwise.",
      icon: Paintbrush,
      render: () => <AppearanceSection />,
    },
    {
      id: "updates",
      label: "Updates",
      title: "Keeping Pinmeld up to date",
      intro: "Hear about new releases of Pinmeld, and choose whether the server installs them by itself.",
      icon: RefreshCw,
      render: () => <UpdatesSection />,
    },
    {
      id: "organisation",
      label: "Organisation",
      title: "Your first organisation",
      intro:
        "People, products and docs belong to an organisation. Create one here, then invite people from its settings. That's the last step.",
      icon: Building2,
      render: () => <OrganisationsSection onCreated={() => undefined} />,
    },
  ];
  return steps.filter((s): s is SetupStep => s !== false);
}
