import { Button, Section } from '@react-email/components';

interface CallToActionProps {
  buttonText: string;
  buttonUrl: string;
}

/** The one main button. No minimum width, so long labels wrap on small phones. */
export const CallToAction = ({ buttonText, buttonUrl }: CallToActionProps) => (
  <Section className="text-center my-5">
    <Button
      href={buttonUrl}
      className="bg-link text-white font-bold text-[17px] leading-[1.4] no-underline rounded-[14px] px-7 py-3.5 inline-block max-w-full box-border"
    >
      {buttonText}
    </Button>
  </Section>
);
