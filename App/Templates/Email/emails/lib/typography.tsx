import { Heading, Text } from '@react-email/components';
import { ReactNode } from 'react';

/** The one big line at the top. */
export const Headline = ({ children }: { children: ReactNode }) => (
  <Heading as="h1" className="text-[26px] leading-[1.3] text-ink font-bold m-0 mb-1.5 break-words">
    {children}
  </Heading>
);

/** The line under the headline: what happened, in one or two short sentences. */
export const Lead = ({ children }: { children: ReactNode }) => (
  <Text className="text-[17px] leading-[1.5] text-ink m-0 mb-[18px] break-words">{children}</Text>
);

/** Notes below the button. Keep each one to a single idea. */
export const Paragraph = ({ children }: { children: ReactNode }) => (
  <Text className="text-[16px] leading-[1.5] text-ink m-0 mb-2.5 break-words">{children}</Text>
);
